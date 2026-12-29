using Azure;
using System.Net;
using System.Text;
using System.Text.Json;
using Azure.Core.Pipeline;
using Azure.Data.Tables;
using Moq;
using Niobium.Database.StorageTable;
using Microsoft.Extensions.Logging.Abstractions;
using Niobium.Messaging;
using Niobium.Notification;

namespace Niobium.Identity.API.Core.Tests;

/// <summary>Actual signed repository and SDK paths with a private, non-forwarding invented response handler.</summary>
[TestClass]
public sealed class DeliveredLoginRepositoryOutcomeAdapterTests
{
    private static readonly DeliveredLoginKey Key = new("fictional-partition", "fictional-row");
    private static readonly Guid FictionalUser = new("11111111-1111-4111-8111-111111111111");
    private static readonly Guid FictionalMarker = new("22222222-2222-4222-8222-222222222222");
    private const string Before = "W/\"fictional-before\"";
    private const string After = "W/\"fictional-after\"";
    private const string Opaque = "fictional-opaque-value";
    private static readonly string[] SparseFields = ["PartitionKey", "RowKey", "Credentials", "AttemptsLeft"];

    [TestMethod]
    public async Task UnqualifiedFactoryNeverObtainsAClient()
    {
        foreach ((bool mode, bool single) in new[] { (false, false), (false, true), (true, false) })
        {
            using Fixture fixture = new() { Mode = mode, Single = single };
            Assert.AreEqual(LoginLifecycleReadOutcome.Unknown, (await fixture.Adapter.ReadLoginAsync(Key, default)).Outcome);
            Assert.AreEqual(LoginLifecycleReadOutcome.Unknown, (await fixture.Adapter.ReadUserAsync(FictionalUser, default)).Outcome);
            Assert.AreEqual(LoginLifecycleWriteOutcome.Unknown, await fixture.Adapter.WriteCredentialAsync(Key, Before, Opaque, 2, default));
            fixture.Factory.Verify(f => f.CreateClientAsync(It.IsAny<IEnumerable<DatabasePermissions>>(),
                It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Never);
            Assert.AreEqual(0, fixture.Handler.Calls);
        }
    }

    [TestMethod]
    public async Task CompleteExactLoginObservationPreservesExplicitAndOmittedFields()
    {
        using Fixture fixture = new();
        Dictionary<string, object> row = Row(Key);
        row["User@odata.type"] = "Edm.Guid"; row["User"] = FictionalUser;
        row["RegistrationPending"] = false;
        row["RegistrationID@odata.type"] = "Edm.Guid"; row["RegistrationID"] = FictionalMarker;
        row["Credentials"] = Opaque; row["AttemptsLeft"] = 2;
        fixture.ExpectRead(nameof(Login), Key, () => Success(row));
        var present = await fixture.Adapter.ReadLoginAsync(Key, default);
        Assert.AreEqual(LoginLifecycleReadOutcome.Present, present.Outcome);
        Assert.IsNotNull(present.Snapshot); Assert.AreEqual(Key, present.Snapshot.Key);
        Assert.AreEqual(Before, present.Snapshot.Version);
        Assert.AreEqual(LegacyGuidField.Present(FictionalUser), present.Snapshot.User);
        Assert.AreEqual(LegacyPendingField.False, present.Snapshot.Pending);
        Assert.AreEqual(LegacyGuidField.Present(FictionalMarker), present.Snapshot.Registration);
        Assert.IsTrue(present.Snapshot.CredentialsObserved);
        Assert.AreEqual(Opaque, present.Snapshot.Credentials); Assert.AreEqual(2, present.Snapshot.AttemptsLeft);
        Assert.IsNull(present.Snapshot.LegacyPreparation);

        row.Remove("RegistrationPending"); row.Remove("RegistrationID"); row.Remove("RegistrationID@odata.type");
        row.Remove("Credentials"); row.Remove("AttemptsLeft");
        fixture.ExpectRead(nameof(Login), Key, () => Success(row));
        present = await fixture.Adapter.ReadLoginAsync(Key, default);
        Assert.AreEqual(LoginLifecycleReadOutcome.Present, present.Outcome);
        Assert.IsNotNull(present.Snapshot); Assert.AreEqual(LegacyPendingField.Missing, present.Snapshot.Pending);
        Assert.AreEqual(LegacyGuidFieldState.Missing, present.Snapshot.Registration.State);
        Assert.IsFalse(present.Snapshot.CredentialsObserved);
        Assert.IsNull(present.Snapshot.Credentials); Assert.IsNull(present.Snapshot.AttemptsLeft);
        Assert.IsNull(present.Snapshot.LegacyPreparation);
        fixture.AssertCalls(2);
    }

    [TestMethod]
    public async Task HistoricalSendMetadataObservesOnlyCompleteSameReadVersionBoundShape()
    {
        using Fixture fixture = new();
        DateTimeOffset start = new(2030, 2, 3, 4, 5, 6, TimeSpan.Zero);
        DateTimeOffset sent = start.AddMinutes(12).AddMilliseconds(123);
        foreach ((bool recordedConsumed, int attempts) in new[] { (false, 3), (false, 0), (true, 0) })
        {
            Dictionary<string, object> row = HistoricalSendRow(start, sent, 4, recordedConsumed, attempts);
            row["odata.etag"] = After;
            fixture.ExpectRead(nameof(Login), Key, () => Success(row));
            DeliveredLoginRead read = await fixture.Adapter.ReadLoginAsync(Key, default);
            Assert.AreEqual(LoginLifecycleReadOutcome.Present, read.Outcome);
            Assert.IsNotNull(read.Snapshot);
            Assert.AreEqual(After, read.Snapshot.Version);
            Assert.IsFalse(read.Snapshot.CredentialsObserved);
            Assert.IsNull(read.Snapshot.LegacyPreparation);
            Assert.AreEqual(LegacySendMetadataShape.ObservedHistoricalWindowShape, read.LegacySendObservation.Shape);
            LegacySendMetadata? metadata = read.LegacySendObservation.Metadata;
            Assert.IsNotNull(metadata);
            Assert.AreEqual(Key, metadata.Key);
            Assert.AreEqual(read.Snapshot.Version, metadata.Version);
            Assert.IsTrue(metadata.WindowStart.EqualsExact(start));
            Assert.IsTrue(metadata.SentAt.EqualsExact(sent));
            Assert.AreEqual(4, metadata.Sends);
            Assert.AreEqual(recordedConsumed, metadata.RecordedConsumedFlag);
            Assert.AreEqual(attempts, metadata.AttemptsLeft);
            Assert.AreEqual(nameof(LegacySendMetadata), metadata.ToString());
            Assert.AreEqual(nameof(LegacySendMetadataObservation), read.LegacySendObservation.ToString());
        }
        fixture.AssertCalls(3);
    }

    [TestMethod]
    public async Task OmittedAndContradictoryHistoricalSendMetadataNeverBecomePreparation()
    {
        using Fixture fixture = new();
        DateTimeOffset start = new(2030, 2, 3, 4, 5, 6, TimeSpan.Zero);
        DateTimeOffset sent = start.AddMinutes(12);
        var noFields = Row(Key);
        fixture.ExpectRead(nameof(Login), Key, () => Success(noFields));
        DeliveredLoginRead absent = await fixture.Adapter.ReadLoginAsync(Key, default);
        Assert.AreEqual(LoginLifecycleReadOutcome.Present, absent.Outcome);
        Assert.AreEqual(LegacySendMetadataShape.Unobserved, absent.LegacySendObservation.Shape);
        Assert.IsNull(absent.LegacySendObservation.Metadata);
        Assert.IsNull(absent.Snapshot!.LegacyPreparation);
        var suppliedZero = Row(Key);
        suppliedZero["Sends"] = 0; suppliedZero["AttemptsLeft"] = 0; suppliedZero["EmailChallengeConsumed"] = false;
        fixture.ExpectRead(nameof(Login), Key, () => Success(suppliedZero));
        var zero = await fixture.Adapter.ReadLoginAsync(Key, default);
        Assert.AreEqual(LoginLifecycleReadOutcome.Present, zero.Outcome);
        Assert.AreEqual(LegacySendMetadataShape.Unresolved, zero.LegacySendObservation.Shape);
        Assert.IsNull(zero.LegacySendObservation.Metadata);
        Assert.IsNull(zero.Snapshot!.LegacyPreparation);

        Action<Dictionary<string, object>>[] contradictions =
        [
            row => row.Remove("WindowStart"), row => row.Remove("SentAt"), row => row.Remove("Sends"),
            row => row.Remove("EmailChallengeConsumed"), row => row.Remove("AttemptsLeft"),
            row => row["windowStart"] = start, row => row["sends"] = 4,
            row => { row.Remove("WindowStart@odata.type"); row["WindowStart"] = "fictional"; },
            row => { row.Remove("SentAt@odata.type"); row["SentAt"] = "fictional"; },
            row => row["WindowStart"] = sent.AddTicks(1), row => row["SentAt"] = start.AddHours(1),
            row => row["WindowStart"] = default(DateTimeOffset), row => row["SentAt"] = default(DateTimeOffset),
            row => row["Sends"] = 0, row => row["Sends"] = -1, row => row["Sends"] = 6, row => row["Sends"] = "4",
            row => row["EmailChallengeConsumed"] = "false", row => row["EmailChallengeConsumed"] = true,
            row => row["AttemptsLeft"] = -1, row => row["AttemptsLeft"] = 6,
        ];
        foreach (var contradict in contradictions)
        {
            var row = HistoricalSendRow(start, sent, 4, false, 3);
            contradict(row);
            fixture.ExpectRead(nameof(Login), Key, () => Success(row));
            var read = await fixture.Adapter.ReadLoginAsync(Key, default);
            // A malformed SDK response can refuse the whole read. A positive
            // current-row observation still cannot qualify ambiguous metadata.
            if (read.Outcome == LoginLifecycleReadOutcome.Present)
            {
                Assert.AreEqual(LegacySendMetadataShape.Unresolved, read.LegacySendObservation.Shape);
                Assert.IsNull(read.Snapshot!.LegacyPreparation);
            }
            else
                Assert.AreEqual(LoginLifecycleReadOutcome.Unknown, read.Outcome);
            Assert.IsNull(read.LegacySendObservation.Metadata);
        }
        var wrongRow = HistoricalSendRow(start, sent, 4, false, 3);
        wrongRow["RowKey"] = "fictional-other-row";
        fixture.ExpectRead(nameof(Login), Key, () => Success(wrongRow));
        var mismatched = await fixture.Adapter.ReadLoginAsync(Key, default);
        Assert.AreEqual(LoginLifecycleReadOutcome.Unknown, mismatched.Outcome);
        Assert.AreEqual(LegacySendMetadataShape.Unobserved, mismatched.LegacySendObservation.Shape);
        Assert.IsNull(mismatched.LegacySendObservation.Metadata);
        var wrongVersion = HistoricalSendRow(start, sent, 4, false, 3);
        wrongVersion["odata.etag"] = "fictional-not-an-entity-tag";
        fixture.ExpectRead(nameof(Login), Key, () => Success(wrongVersion, Before));
        var unqualified = await fixture.Adapter.ReadLoginAsync(Key, default);
        Assert.AreEqual(LoginLifecycleReadOutcome.Unknown, unqualified.Outcome);
        Assert.AreEqual(LegacySendMetadataShape.Unobserved, unqualified.LegacySendObservation.Shape);
        Assert.IsNull(unqualified.LegacySendObservation.Metadata);
        fixture.ExpectRead(nameof(Login), Key, () => Failure(HttpStatusCode.NotFound, "EntityNotFound"));
        var missing = await fixture.Adapter.ReadLoginAsync(Key, default);
        Assert.AreEqual(LoginLifecycleReadOutcome.Missing, missing.Outcome);
        Assert.AreEqual(LegacySendMetadataShape.Unobserved, missing.LegacySendObservation.Shape);
        fixture.ExpectRead(nameof(Login), Key, () => Failure(HttpStatusCode.NotFound, "TableNotFound"));
        var unknown = await fixture.Adapter.ReadLoginAsync(Key, default);
        Assert.AreEqual(LoginLifecycleReadOutcome.Unknown, unknown.Outcome);
        Assert.AreEqual(LegacySendMetadataShape.Unobserved, unknown.LegacySendObservation.Shape);
        fixture.AssertCalls(contradictions.Length + 6);
    }

    [TestMethod]
    public async Task ResidualHistoricalSendFieldsDoNotBecomePreparationOrAlterExistingOpaqueObservation()
    {
        using Fixture fixture = new();
        DateTimeOffset start = new(2030, 2, 3, 4, 5, 6, TimeSpan.Zero);
        var row = HistoricalSendRow(start, start.AddMinutes(12), 3, false, 2);
        row["Credentials"] = Opaque;
        fixture.ExpectRead(nameof(Login), Key, () => Success(row));
        var read = await fixture.Adapter.ReadLoginAsync(Key, default);
        Assert.AreEqual(LoginLifecycleReadOutcome.Present, read.Outcome);
        Assert.IsNotNull(read.Snapshot);
        Assert.IsTrue(read.Snapshot.CredentialsObserved);
        Assert.AreEqual(Opaque, read.Snapshot.Credentials);
        Assert.IsNull(read.Snapshot.LegacyPreparation);
        Assert.AreEqual(LegacySendMetadataShape.ObservedHistoricalWindowShape, read.LegacySendObservation.Shape);
        Assert.AreEqual(Before, read.LegacySendObservation.Metadata!.Version);
        row["odata.etag"] = After;
        row["Sends"] = 4;
        fixture.ExpectRead(nameof(Login), Key, () => Success(row));
        var successor = await fixture.Adapter.ReadLoginAsync(Key, default);
        Assert.AreEqual(LoginLifecycleReadOutcome.Present, successor.Outcome);
        Assert.IsNull(successor.Snapshot!.LegacyPreparation);
        Assert.AreEqual(After, successor.LegacySendObservation.Metadata!.Version);
        Assert.AreEqual(4, successor.LegacySendObservation.Metadata.Sends);
        Assert.AreEqual(3, read.LegacySendObservation.Metadata.Sends);
        fixture.AssertCalls(2);
    }

    private static Dictionary<string, object> HistoricalSendRow(DateTimeOffset start, DateTimeOffset sent,
        int sends, bool recordedConsumed, int attempts)
    {
        Dictionary<string, object> row = Row(Key);
        row["WindowStart@odata.type"] = "Edm.DateTime"; row["WindowStart"] = start;
        row["SentAt@odata.type"] = "Edm.DateTime"; row["SentAt"] = sent;
        row["Sends"] = sends; row["EmailChallengeConsumed"] = recordedConsumed; row["AttemptsLeft"] = attempts;
        return row;
    }

    [TestMethod]
    public async Task MissingRowIsDistinctFromUnavailableMalformedAndOtherKey()
    {
        using Fixture fixture = new();
        fixture.ExpectRead(nameof(Login), Key, () => Failure(HttpStatusCode.NotFound, "EntityNotFound"));
        Assert.AreEqual(LoginLifecycleReadOutcome.Missing, (await fixture.Adapter.ReadLoginAsync(Key, default)).Outcome);
        fixture.ExpectRead(nameof(Login), Key, () => Failure(HttpStatusCode.NotFound, "TableNotFound"));
        Assert.AreEqual(LoginLifecycleReadOutcome.Unknown, (await fixture.Adapter.ReadLoginAsync(Key, default)).Outcome);
        fixture.ExpectRead(nameof(Login), Key, () => Failure(HttpStatusCode.Forbidden, "AuthorizationFailure"));
        Assert.AreEqual(LoginLifecycleReadOutcome.Unknown, (await fixture.Adapter.ReadLoginAsync(Key, default)).Outcome);
        fixture.ExpectRead(nameof(Login), Key, () => Success(Row(new(Key.Partition, "other-fictional-row"))));
        Assert.AreEqual(LoginLifecycleReadOutcome.Unknown, (await fixture.Adapter.ReadLoginAsync(Key, default)).Outcome);

        var malformed = Row(Key);
        malformed["User"] = "fictional-wrong-type"; malformed["RegistrationPending"] = 1;
        malformed["RegistrationID"] = "fictional-wrong-type"; malformed["Credentials"] = 3;
        fixture.ExpectRead(nameof(Login), Key, () => Success(malformed));
        var result = await fixture.Adapter.ReadLoginAsync(Key, default);
        Assert.AreEqual(LoginLifecycleReadOutcome.Present, result.Outcome);
        Assert.IsNotNull(result.Snapshot);
        Assert.AreEqual(LegacyGuidFieldState.Invalid, result.Snapshot.User.State);
        Assert.AreEqual(LegacyGuidFieldState.Invalid, result.Snapshot.Registration.State);
        Assert.AreEqual(LegacyPendingField.Invalid, result.Snapshot.Pending);
        Assert.IsFalse(result.Snapshot.CredentialsObserved); Assert.IsNull(result.Snapshot.Credentials);
        malformed["AttemptsLeft"] = "fictional-wrong-type";
        fixture.ExpectRead(nameof(Login), Key, () => Success(malformed));
        Assert.AreEqual(LoginLifecycleReadOutcome.Unknown, (await fixture.Adapter.ReadLoginAsync(Key, default)).Outcome);
        malformed.Remove("AttemptsLeft"); malformed["registrationPending"] = false;
        fixture.ExpectRead(nameof(Login), Key, () => Success(malformed));
        Assert.AreEqual(LoginLifecycleReadOutcome.Unknown, (await fixture.Adapter.ReadLoginAsync(Key, default)).Outcome);
        fixture.AssertCalls(7);
    }

    [TestMethod]
    public async Task UserObservationNeverTurnsOmittedOrMalformedDisabledIntoActive()
    {
        using Fixture fixture = new();
        DeliveredLoginKey userKey = new(User.BuildPartitionKey(FictionalUser), User.BuildRowKey(FictionalUser));
        var raw = Row(userKey);
        fixture.ExpectRead(nameof(User), userKey, () => Success(raw));
        var result = await fixture.Adapter.ReadUserAsync(FictionalUser, default);
        Assert.AreEqual(LoginLifecycleReadOutcome.Present, result.Outcome);
        Assert.AreEqual(FictionalUser, result.UserId);
        Assert.IsNull(result.Disabled); Assert.AreEqual(LegacyGuidFieldState.Missing, result.Registration.State);
        raw["Disabled"] = false; raw["RegistrationID@odata.type"] = "Edm.Guid"; raw["RegistrationID"] = FictionalMarker;
        fixture.ExpectRead(nameof(User), userKey, () => Success(raw));
        result = await fixture.Adapter.ReadUserAsync(FictionalUser, default);
        Assert.AreEqual(false, result.Disabled); Assert.AreEqual(LegacyGuidField.Present(FictionalMarker), result.Registration);
        raw["Disabled"] = true;
        fixture.ExpectRead(nameof(User), userKey, () => Success(raw));
        Assert.AreEqual(true, (await fixture.Adapter.ReadUserAsync(FictionalUser, default)).Disabled);
        raw["Disabled"] = "fictional-wrong-type";
        fixture.ExpectRead(nameof(User), userKey, () => Success(raw));
        Assert.IsNull((await fixture.Adapter.ReadUserAsync(FictionalUser, default)).Disabled);
        fixture.ExpectRead(nameof(User), userKey, () => Failure(HttpStatusCode.NotFound, "EntityNotFound"));
        Assert.AreEqual(LoginLifecycleReadOutcome.Missing, (await fixture.Adapter.ReadUserAsync(FictionalUser, default)).Outcome);
        fixture.ExpectRead(nameof(User), userKey, () => Failure(HttpStatusCode.NotFound, "TableNotFound"));
        Assert.AreEqual(LoginLifecycleReadOutcome.Unknown, (await fixture.Adapter.ReadUserAsync(FictionalUser, default)).Outcome);
        fixture.AssertCalls(6);
    }

    [TestMethod]
    public async Task ExactPositivelyObservedCreatedFlowsThroughLoginAndUserWithoutTimestampFallback()
    {
        using Fixture fixture = new();
        DateTimeOffset created = new(2030, 1, 2, 3, 4, 5, TimeSpan.Zero);
        DateTimeOffset modified = created.AddHours(2);
        DeliveredLoginKey userKey = new(User.BuildPartitionKey(FictionalUser), User.BuildRowKey(FictionalUser));
        foreach (bool user in new[] { false, true })
        {
            var key = user ? userKey : Key;
            string table = user ? nameof(User) : nameof(Login);
            var row = Row(key);
            row["Timestamp@odata.type"] = "Edm.DateTime";
            row["Timestamp"] = modified;
            fixture.ExpectRead(table, key, () => Success(row));
            if (user)
            {
                var absent = await fixture.Adapter.ReadUserAsync(FictionalUser, default);
                Assert.AreEqual(LoginLifecycleReadOutcome.Present, absent.Outcome);
                Assert.IsNull(absent.ObservedCreatedAt);
            }
            else
            {
                var absent = await fixture.Adapter.ReadLoginAsync(Key, default);
                Assert.AreEqual(LoginLifecycleReadOutcome.Present, absent.Outcome);
                Assert.IsNotNull(absent.Snapshot);
                Assert.IsNull(absent.Snapshot.ObservedCreatedAt);
            }
            row["Created@odata.type"] = "Edm.DateTime";
            row["Created"] = created;
            fixture.ExpectRead(table, key, () => Success(row));
            DateTimeOffset? observed;
            if (user)
            {
                var present = await fixture.Adapter.ReadUserAsync(FictionalUser, default);
                Assert.AreEqual(LoginLifecycleReadOutcome.Present, present.Outcome);
                observed = present.ObservedCreatedAt;
            }
            else
            {
                var present = await fixture.Adapter.ReadLoginAsync(Key, default);
                Assert.AreEqual(LoginLifecycleReadOutcome.Present, present.Outcome);
                Assert.IsNotNull(present.Snapshot);
                observed = present.Snapshot.ObservedCreatedAt;
            }
            Assert.IsTrue(observed is DateTimeOffset time && time.EqualsExact(created));
            Assert.AreNotEqual(modified, observed);
        }
        fixture.AssertCalls(4);
    }

    [TestMethod]
    public async Task MalformedOrNoncanonicalCreatedCannotBecomePositiveOrUnobservedRead()
    {
        using Fixture fixture = new();
        DeliveredLoginKey userKey = new(User.BuildPartitionKey(FictionalUser), User.BuildRowKey(FictionalUser));
        foreach (bool user in new[] { false, true })
        {
            var key = user ? userKey : Key;
            string table = user ? nameof(User) : nameof(Login);
            foreach (bool alias in new[] { false, true })
            {
                var row = Row(key);
                row[alias ? "created" : "Created"] = "fictional-wrong-type";
                fixture.ExpectRead(table, key, () => Success(row));
                if (user)
                {
                    var rejected = await fixture.Adapter.ReadUserAsync(FictionalUser, default);
                    Assert.AreEqual(LoginLifecycleReadOutcome.Unknown, rejected.Outcome);
                    Assert.IsNull(rejected.ObservedCreatedAt);
                }
                else
                {
                    var rejected = await fixture.Adapter.ReadLoginAsync(Key, default);
                    Assert.AreEqual(LoginLifecycleReadOutcome.Unknown, rejected.Outcome);
                    Assert.IsNull(rejected.Snapshot);
                }
            }
        }
        fixture.AssertCalls(4);
    }

    [TestMethod]
    public async Task ExistingCredentialMergeReadbackRefusesMalformedCreationWithoutRepeatingWrite()
    {
        using Fixture fixture = new();
        var winner = Row(Key);
        winner["odata.etag"] = After;
        winner["Credentials"] = Opaque;
        winner["AttemptsLeft"] = 2;
        winner["Created"] = "fictional-wrong-type";
        fixture.ExpectWrite(HttpStatusCode.NoContent, After);
        fixture.ExpectRead(nameof(Login), Key, () => Success(winner));
        Assert.AreEqual(LoginLifecycleWriteOutcome.Unknown,
            await fixture.Adapter.WriteCredentialAsync(Key, Before, Opaque, 2, default));
        fixture.AssertCalls(2);
    }

    [TestMethod]
    public async Task ConditionalSingletonMergeUsesOnlyExactOpaqueFieldsAndAcknowledgement()
    {
        using Fixture fixture = new();
        var winner = Row(Key);
        winner["odata.etag"] = After; winner["Credentials"] = Opaque; winner["AttemptsLeft"] = 2;
        fixture.ExpectWrite(HttpStatusCode.NoContent, After);
        fixture.ExpectRead(nameof(Login), Key, () => Success(winner));
        Assert.AreEqual(LoginLifecycleWriteOutcome.Confirmed, await fixture.Adapter.WriteCredentialAsync(Key, Before, Opaque, 2, default));
        // The generic update projection does not include a response ETag.
        // The distinct exact read, not the echoed outgoing fields, qualifies it.
        fixture.ExpectWrite(HttpStatusCode.NoContent);
        fixture.ExpectRead(nameof(Login), Key, () => Success(winner));
        Assert.AreEqual(LoginLifecycleWriteOutcome.Confirmed, await fixture.Adapter.WriteCredentialAsync(Key, Before, Opaque, 2, default));
        winner["odata.etag"] = Before;
        fixture.ExpectWrite(HttpStatusCode.NoContent, Before);
        fixture.ExpectRead(nameof(Login), Key, () => Success(winner));
        Assert.AreEqual(LoginLifecycleWriteOutcome.Unknown, await fixture.Adapter.WriteCredentialAsync(Key, Before, Opaque, 2, default));
        winner["odata.etag"] = After; winner["AttemptsLeft"] = 3;
        fixture.ExpectWrite(HttpStatusCode.NoContent, After);
        fixture.ExpectRead(nameof(Login), Key, () => Success(winner));
        Assert.AreEqual(LoginLifecycleWriteOutcome.Unknown, await fixture.Adapter.WriteCredentialAsync(Key, Before, Opaque, 2, default));
        fixture.ExpectWrite(HttpStatusCode.NoContent, After);
        fixture.ExpectRead(nameof(Login), Key, () => Failure(HttpStatusCode.NotFound, "EntityNotFound"));
        Assert.AreEqual(LoginLifecycleWriteOutcome.Unknown, await fixture.Adapter.WriteCredentialAsync(Key, Before, Opaque, 2, default));
        foreach (string version in new[] { "*", " * ", "", " ", " " + Before })
            Assert.AreEqual(LoginLifecycleWriteOutcome.Unknown, await fixture.Adapter.WriteCredentialAsync(Key, version, Opaque, 2, default));
        Assert.AreEqual(LoginLifecycleWriteOutcome.Unknown, await fixture.Adapter.WriteCredentialAsync(Key, Before, Opaque, -1, default));
        Assert.AreEqual(LoginLifecycleWriteOutcome.Unknown, await fixture.Adapter.WriteCredentialAsync(Key, Before, Opaque, 6, default));
        Assert.AreEqual(LoginLifecycleWriteOutcome.Unknown, await fixture.Adapter.WriteCredentialAsync(Key, Before, "", 2, default));
        Assert.AreEqual(LoginLifecycleWriteOutcome.Unknown, await fixture.Adapter.WriteCredentialAsync(Key, Before, " ", 2, default));
        Assert.AreEqual(LoginLifecycleWriteOutcome.Unknown, await fixture.Adapter.WriteCredentialAsync(default, Before, Opaque, 2, default));
        fixture.AssertCalls(10);
    }

    [TestMethod]
    public async Task CanonicalSingleVersionRequiredForBothConditionalAndObservedVersion()
    {
        using Fixture fixture = new();
        string[] refused = ["", " ", "*", " * ", "fictional-unquoted", "\"\"", "\"*\"", "W/\"*\"",
            " " + Before, Before + " ", Before + ", " + After, "W/\"fictional space\"", "w/\"fictional-weak\""];
        foreach (string version in refused)
        {
            Assert.AreEqual(LoginLifecycleWriteOutcome.Unknown, await fixture.Adapter.WriteCredentialAsync(Key, version, Opaque, 2, default));
        }
        fixture.AssertCalls(0);
        foreach (string version in refused)
        {
            var row = Row(Key); row["odata.etag"] = version;
            fixture.ExpectRead(nameof(Login), Key, () => Success(row, Before));
            Assert.AreEqual(LoginLifecycleReadOutcome.Unknown, (await fixture.Adapter.ReadLoginAsync(Key, default)).Outcome);
        }
        var strong = Row(Key); strong["odata.etag"] = "\"fictional-strong\"";
        fixture.ExpectRead(nameof(Login), Key, () => Success(strong));
        var observed = await fixture.Adapter.ReadLoginAsync(Key, default);
        Assert.AreEqual(LoginLifecycleReadOutcome.Present, observed.Outcome);
        Assert.AreEqual(strong["odata.etag"], observed.Snapshot!.Version);
        var invalidWinner = Row(Key); invalidWinner["odata.etag"] = Before + ", " + After;
        invalidWinner["Credentials"] = Opaque; invalidWinner["AttemptsLeft"] = 2;
        fixture.ExpectWrite(HttpStatusCode.NoContent, After);
        fixture.ExpectRead(nameof(Login), Key, () => Success(invalidWinner, After));
        Assert.AreEqual(LoginLifecycleWriteOutcome.Unknown, await fixture.Adapter.WriteCredentialAsync(Key, Before, Opaque, 2, default));
        fixture.AssertCalls(refused.Length + 3);
    }

    [TestMethod]
    public async Task OnlyExactNotCommittedStaleOutcomeIsRejectedAndNoWriteIsRepeated()
    {
        using Fixture fixture = new();
        fixture.ExpectWrite(HttpStatusCode.PreconditionFailed, error: "UpdateConditionNotSatisfied");
        Assert.AreEqual(LoginLifecycleWriteOutcome.Rejected, await fixture.Adapter.WriteCredentialAsync(Key, Before, Opaque, 2, default));
        fixture.ExpectWrite(HttpStatusCode.Conflict, error: "EntityAlreadyExists");
        Assert.AreEqual(LoginLifecycleWriteOutcome.Unknown, await fixture.Adapter.WriteCredentialAsync(Key, Before, Opaque, 2, default));
        fixture.ExpectWrite(HttpStatusCode.ServiceUnavailable, error: "ServerBusy");
        Assert.AreEqual(LoginLifecycleWriteOutcome.Unknown, await fixture.Adapter.WriteCredentialAsync(Key, Before, Opaque, 2, default));
        fixture.ExpectWrite(HttpStatusCode.NotFound, error: "EntityNotFound");
        Assert.AreEqual(LoginLifecycleWriteOutcome.Unknown, await fixture.Adapter.WriteCredentialAsync(Key, Before, Opaque, 2, default));
        fixture.AssertCalls(4);
    }

    [TestMethod]
    public async Task CancellationAndObservedFactoryDriftNeverBecomePositiveOutcome()
    {
        using Fixture fixture = new();
        fixture.ExpectRead(nameof(Login), Key, () =>
        {
            fixture.Single = false;
            return Failure(HttpStatusCode.NotFound, "EntityNotFound");
        });
        Assert.AreEqual(LoginLifecycleReadOutcome.Unknown, (await fixture.Adapter.ReadLoginAsync(Key, default)).Outcome);
        fixture.Single = true;
        fixture.ExpectWrite(HttpStatusCode.NoContent, After, during: () => fixture.Mode = false);
        Assert.AreEqual(LoginLifecycleWriteOutcome.Unknown, await fixture.Adapter.WriteCredentialAsync(Key, Before, Opaque, 2, default));
        fixture.Mode = true;
        using CancellationTokenSource cancellation = new();
        fixture.ExpectRead(nameof(Login), Key, () =>
        {
            cancellation.Cancel();
            return Success(Row(Key));
        });
        await Assert.ThrowsAsync<OperationCanceledException>(() => fixture.Adapter.ReadLoginAsync(Key, cancellation.Token));
        await Assert.ThrowsAsync<OperationCanceledException>(() => fixture.Adapter.WriteCredentialAsync(Key, Before, Opaque, 2, cancellation.Token));
        using CancellationTokenSource afterWrite = new();
        var winner = Row(Key); winner["odata.etag"] = After; winner["Credentials"] = Opaque; winner["AttemptsLeft"] = 2;
        fixture.ExpectWrite(HttpStatusCode.NoContent, After);
        fixture.ExpectRead(nameof(Login), Key, () => { afterWrite.Cancel(); return Success(winner); });
        await Assert.ThrowsAsync<OperationCanceledException>(() => fixture.Adapter.WriteCredentialAsync(Key, Before, Opaque, 2, afterWrite.Token));
        fixture.ExpectWrite(HttpStatusCode.PreconditionFailed, error: "UpdateConditionNotSatisfied", during: () => fixture.Mode = false);
        Assert.AreEqual(LoginLifecycleWriteOutcome.Unknown, await fixture.Adapter.WriteCredentialAsync(Key, Before, Opaque, 2, default));
        fixture.AssertCalls(6);
    }

    // Test-only composition of the already reviewed partial SDK facet, owning
    // existing-row delivery flow, and outgoing channel. The strict port only
    // forwards the two already implemented operations; every User, create,
    // reserve, link and proof-verification method remains forbidden.
    private sealed class ExistingDeliveryComposition : IDisposable
    {
        internal static readonly Guid Application = new("10000000-0000-0000-0000-000000000001");
        internal const string Mailbox = "invented@example.invalid";
        internal static readonly DateTimeOffset Start = new(2030, 1, 2, 3, 4, 5, TimeSpan.Zero);
        internal static readonly DateTimeOffset Created = Start.AddDays(-1);
        internal static readonly DateTimeOffset Window = Start.AddMinutes(-15);
        internal static readonly DeliveredLoginKey SelectedKey = new(
            Login.BuildPartitionKey(AuthenticationKind.Email, Application.ToKey()), Login.BuildRowKey(Mailbox));
        private static readonly string InventedVerifier = new('A', 64);
        internal static readonly SuppliedDeliveredProof Supplied = new("fictional-new-operation", "012345", InventedVerifier);
        internal static readonly string Prior = DeliveredCredentialRepresentation.FromEstablished(
            "fictional-prior-operation", Start.AddMinutes(-3), Window, 2, Start.AddMinutes(-2), InventedVerifier).Serialize();
        internal static readonly string Replacement = DeliveredCredentialRepresentation.FromEstablished(
            Supplied.OperationId, Start, Window, 3, Start.AddMinutes(1), Supplied.ProtectedVerifier).Serialize();

        internal readonly Fixture Repository = new(SelectedKey);
        internal readonly Mock<IDeliveredLoginLifecycleStore> Store = new(MockBehavior.Strict);
        internal readonly Mock<IDeliveredLoginProofPolicy> Policy = new(MockBehavior.Strict);
        internal readonly Mock<IMessagingBroker<NotifyCommand>> Broker = new(MockBehavior.Strict);
        internal readonly CancellationTokenSource Cancellation = new();
        internal readonly CompositionClock Clock = new();
        internal TOTPLoginLifecycle Flow { get; }
        internal CancellationToken Token => Cancellation.Token;

        internal ExistingDeliveryComposition()
        {
            Store.Setup(x => x.ReadLoginAsync(SelectedKey, Token))
                .Returns(() => Repository.Adapter.ReadLoginAsync(SelectedKey, Token));
            Store.Setup(x => x.WriteCredentialAsync(SelectedKey, Before, Replacement, 5, Token))
                .Returns(() => Repository.Adapter.WriteCredentialAsync(SelectedKey, Before, Replacement, 5, Token));
            Policy.Setup(x => x.ObserveExistingScope(Application)).Returns(LoginLifecycleScope.Admitted);
            Policy.Setup(x => x.AcquireIssuancePermit()).Returns(LoginLifecyclePermit.Granted);
            Policy.Setup(x => x.Establish(SelectedKey, Start)).Returns(Supplied);
            Flow = new(Store.Object, Policy.Object, new DeliveredNotificationChannel(Broker.Object, Clock),
                Clock, () => throw new InvalidOperationException("Existing-row delivery cannot allocate a User."));
        }

        internal sealed class CompositionClock : TimeProvider
        {
            internal DateTimeOffset Now = Start;
            public override DateTimeOffset GetUtcNow() => Now;
        }

        internal Dictionary<string, object> LoginRow(bool replacement)
        {
            var row = Row(SelectedKey);
            row["odata.etag"] = replacement ? After : Before;
            row["User@odata.type"] = "Edm.Guid"; row["User"] = FictionalUser;
            row["RegistrationPending"] = false;
            row["Created@odata.type"] = "Edm.DateTime"; row["Created"] = Created;
            row["Credentials"] = replacement ? Replacement : Prior;
            row["AttemptsLeft"] = replacement ? 5 : 3;
            return row;
        }

        internal void ExpectOriginal() => Repository.ExpectRead(nameof(Login), SelectedKey, () => Success(LoginRow(false)));
        internal void ExpectMerge(HttpStatusCode status = HttpStatusCode.NoContent, string? error = null) =>
            Repository.ExpectWrite(status, After, error, expectedOpaque: Replacement, expectedAttempts: 5);
        internal void ExpectAcknowledgement() => Repository.ExpectRead(nameof(Login), SelectedKey, () => Success(LoginRow(true)));
        internal void ExpectFinal(Func<Dictionary<string, object>, Dictionary<string, object>>? change = null, Action? during = null) =>
            Repository.ExpectRead(nameof(Login), SelectedKey, () =>
            {
                var row = LoginRow(true);
                during?.Invoke();
                return Success(change is null ? row : change(row));
            });

        internal Task<AppLoginLifecycleResult> Request() => Flow.RequestEmailAsync(Application, Mailbox, Token);
        internal void VerifyCalls(int sdkCalls, int reads, int writes, int supplied, int sends)
        {
            Repository.AssertCalls(sdkCalls);
            Store.Verify(x => x.ReadLoginAsync(SelectedKey, Token), Times.Exactly(reads));
            Store.Verify(x => x.WriteCredentialAsync(SelectedKey, Before, Replacement, 5, Token), Times.Exactly(writes));
            Store.VerifyNoOtherCalls();
            Policy.Verify(x => x.ObserveExistingScope(Application), Times.Once);
            Policy.Verify(x => x.AcquireIssuancePermit(), Times.Once);
            Policy.Verify(x => x.Establish(SelectedKey, Start), Times.Exactly(supplied));
            Policy.VerifyNoOtherCalls();
            Broker.Verify(x => x.EnqueueAsync(It.IsAny<IEnumerable<MessagingEntry<NotifyCommand>>>(), Token), Times.Exactly(sends));
            Broker.VerifyNoOtherCalls();
        }

        public void Dispose()
        {
            Cancellation.Dispose();
            Repository.Dispose();
        }
    }

    [TestMethod]
    public async Task ExistingRowDeliveryComposesActualSignedReadMergeReadbackAndOneCapturingChannel()
    {
        using ExistingDeliveryComposition fixture = new();
        fixture.ExpectOriginal();
        fixture.ExpectMerge();
        fixture.ExpectAcknowledgement();
        fixture.ExpectFinal(during: () => fixture.Clock.Now = ExistingDeliveryComposition.Start.AddMinutes(2));
        fixture.Broker.Setup(x => x.EnqueueAsync(It.IsAny<IEnumerable<MessagingEntry<NotifyCommand>>>(), fixture.Token))
            .Callback<IEnumerable<MessagingEntry<NotifyCommand>>, CancellationToken>((entries, token) =>
            {
                var entry = entries.Single();
                Assert.AreEqual(ExistingDeliveryComposition.Supplied.OperationId, entry.ID);
                Assert.AreEqual(TimeSpan.FromMinutes(8), entry.TimeToLive);
                Assert.AreEqual(fixture.Token, token);
                Assert.IsNull(entry.Schedule);
                fixture.Repository.AssertCalls(4); // no send before both qualified readbacks
            }).Returns(Task.CompletedTask);
        var result = await fixture.Request();
        Assert.AreEqual(LoginLifecycleStatus.DeliveryAccepted, result.Status);
        Assert.IsNull(result.User);
        fixture.VerifyCalls(4, 2, 1, 1, 1);
    }

    [TestMethod]
    public async Task ExistingRowCompositionRefusesUnknownOriginalAndStaleOrUncertainMergeWithoutChannel()
    {
        using (ExistingDeliveryComposition unavailable = new())
        {
            unavailable.Repository.ExpectRead(nameof(Login), ExistingDeliveryComposition.SelectedKey,
                () => Failure(HttpStatusCode.ServiceUnavailable, "ServerBusy"));
            Assert.AreEqual(LoginLifecycleStatus.Unavailable, (await unavailable.Request()).Status);
            unavailable.VerifyCalls(1, 1, 0, 0, 0);
        }
        foreach (var (status, error, outcome) in new[]
        {
            (HttpStatusCode.PreconditionFailed, "UpdateConditionNotSatisfied", LoginLifecycleStatus.Limited),
            (HttpStatusCode.ServiceUnavailable, "ServerBusy", LoginLifecycleStatus.Unavailable)
        })
        {
            using ExistingDeliveryComposition fixture = new();
            fixture.ExpectOriginal();
            fixture.ExpectMerge(status, error);
            Assert.AreEqual(outcome, (await fixture.Request()).Status);
            fixture.VerifyCalls(2, 1, 1, 1, 0);
        }
    }

    [TestMethod]
    public async Task ExistingRowCompositionRequiresBothAcknowledgementAndOwningPreservationReads()
    {
        using (ExistingDeliveryComposition acknowledgement = new())
        {
            acknowledgement.ExpectOriginal();
            acknowledgement.ExpectMerge();
            acknowledgement.Repository.ExpectRead(nameof(Login), ExistingDeliveryComposition.SelectedKey, () =>
            {
                var row = acknowledgement.LoginRow(true);
                row["AttemptsLeft"] = 4;
                return Success(row);
            });
            Assert.AreEqual(LoginLifecycleStatus.Unavailable, (await acknowledgement.Request()).Status);
            acknowledgement.VerifyCalls(3, 1, 1, 1, 0);
        }
        foreach (bool changeCreated in new[] { true, false })
        {
            using ExistingDeliveryComposition fixture = new();
            fixture.ExpectOriginal();
            fixture.ExpectMerge();
            fixture.ExpectAcknowledgement();
            fixture.ExpectFinal(row =>
            {
                if (changeCreated) row["Created"] = ExistingDeliveryComposition.Created.AddDays(1);
                else row["User"] = FictionalMarker; // unrelated invented observed value, not a lookup
                return row;
            });
            Assert.AreEqual(LoginLifecycleStatus.Unavailable, (await fixture.Request()).Status);
            fixture.VerifyCalls(4, 2, 1, 1, 0);
        }
    }

    [TestMethod]
    public async Task ExistingRowCompositionCannotEnqueueAfterExpiryOrCallerCancellationAtFinalRead()
    {
        using (ExistingDeliveryComposition expired = new())
        {
            expired.ExpectOriginal();
            expired.ExpectMerge();
            expired.ExpectAcknowledgement();
            expired.ExpectFinal(during: () => expired.Clock.Now = ExistingDeliveryComposition.Start.AddMinutes(10));
            Assert.AreEqual(LoginLifecycleStatus.Unavailable, (await expired.Request()).Status);
            expired.VerifyCalls(4, 2, 1, 1, 0);
        }
        using ExistingDeliveryComposition cancelled = new();
        cancelled.ExpectOriginal();
        cancelled.ExpectMerge();
        cancelled.ExpectAcknowledgement();
        cancelled.ExpectFinal(during: cancelled.Cancellation.Cancel);
        var failure = await Assert.ThrowsAsync<OperationCanceledException>(cancelled.Request);
        Assert.AreEqual(cancelled.Token, failure.CancellationToken);
        cancelled.VerifyCalls(4, 2, 1, 1, 0);
    }

    // Exact signed generic dictionary mapping, not the owning Login/User
    // create port. Every request is intercepted on this arbitrary fictional
    // table. No credential, proof, actual record, account or provider exists.
    private sealed class GenericCreateContract : IDisposable
    {
        internal const string Table = "FictionalMappingContract";
        internal const string Partition = "fictional-mapping-partition";
        internal const string Record = "fictional-mapping-row";
        internal const string Value = "invented-mapping-value";
        internal static readonly DateTimeOffset Created = new(2030, 1, 2, 3, 4, 5, TimeSpan.Zero);
        internal readonly Mock<IAzureTableClientFactory> Factory = new(MockBehavior.Strict);
        internal readonly ResponseHandler Handler = new();
        internal readonly CloudTableRepository<Dictionary<string, object>> Repository;
        internal readonly CancellationTokenSource Cancellation = new();
        internal CancellationToken Token => Cancellation.Token;
        private int capturedCreates;

        internal GenericCreateContract()
        {
            TableClientOptions options = new() { Transport = new HttpClientTransport(Handler) };
            options.Retry.MaxRetries = 0;
            // Same inert transport-constructor placeholder as the existing
            // fixture; the response handler has no forwarding implementation.
            TableServiceClient storage = new(new Uri("https://fixture.invalid"), new AzureSasCredential("sig=fictional"), options);
            Factory.SetupGet(x => x.ReportSemanticFailures).Returns(true);
            Factory.SetupGet(x => x.GuaranteesSingleAttemptWrites).Returns(true);
            Factory.Setup(x => x.CreateClientAsync(It.Is<IEnumerable<DatabasePermissions>>(
                p => p.SequenceEqual(new[] { DatabasePermissions.Add })), Table, null, Token)).ReturnsAsync(storage);
            Factory.Setup(x => x.CreateClientAsync(It.Is<IEnumerable<DatabasePermissions>>(
                p => p.SequenceEqual(new[] { DatabasePermissions.Query })), Table, Partition, Token)).ReturnsAsync(storage);
            Repository = new(Factory.Object, NullLogger<CloudTableRepository<Dictionary<string, object>>>.Instance)
                { TableName = Table };
        }

        internal static Dictionary<string, object> Supplied(bool withCreated)
        {
            Dictionary<string, object> row = new()
            {
                ["PartitionKey"] = Partition, ["RowKey"] = Record, ["FictionalPayload"] = Value,
            };
            if (withCreated) row["Created"] = Created;
            return row;
        }

        internal void ExpectCreate(bool withCreated, HttpStatusCode status, string? error = null, bool missingResponse = false) =>
            Handler.Expect(async (request, token) =>
            {
                Assert.AreEqual(HttpMethod.Post, request.Method);
                Assert.IsNotNull(request.RequestUri);
                Assert.AreEqual("fixture.invalid", request.RequestUri.Host);
                Assert.AreEqual("/" + Table, request.RequestUri.AbsolutePath);
                Assert.IsNull(request.Headers.Authorization);
                Assert.IsFalse(request.Headers.Contains("If-Match"));
                Assert.IsNotNull(request.Content);
                using JsonDocument body = JsonDocument.Parse(await request.Content.ReadAsStringAsync(token));
                string[] expected = withCreated
                    ? ["PartitionKey", "RowKey", "Created@odata.type", "Created", "FictionalPayload"]
                    : ["PartitionKey", "RowKey", "FictionalPayload"];
                CollectionAssert.AreEquivalent(expected, body.RootElement.EnumerateObject().Select(p => p.Name).ToArray());
                Assert.AreEqual(Partition, body.RootElement.GetProperty("PartitionKey").GetString());
                Assert.AreEqual(Record, body.RootElement.GetProperty("RowKey").GetString());
                Assert.AreEqual(Value, body.RootElement.GetProperty("FictionalPayload").GetString());
                if (withCreated)
                {
                    Assert.AreEqual("Edm.DateTime", body.RootElement.GetProperty("Created@odata.type").GetString());
                    Assert.IsTrue(body.RootElement.GetProperty("Created").GetDateTimeOffset().EqualsExact(Created));
                }
                capturedCreates++;
                if (missingResponse) throw new HttpRequestException("Invented missing generic create response.");
                if (error is not null) return Failure(status, error);
                HttpResponseMessage response = new(status);
                response.Headers.TryAddWithoutValidation("ETag", After);
                return response;
            });

        internal void ExpectReadback() =>
            Handler.Expect(async (request, token) =>
            {
                Assert.AreEqual(HttpMethod.Get, request.Method);
                Assert.IsNotNull(request.RequestUri);
                Assert.AreEqual("fixture.invalid", request.RequestUri.Host);
                Assert.AreEqual($"/{Table}(PartitionKey='{Partition}',RowKey='{Record}')", Uri.UnescapeDataString(request.RequestUri.AbsolutePath));
                Assert.IsNull(request.Headers.Authorization);
                Assert.IsNull(request.Content);
                var returned = Supplied(withCreated: true);
                returned["Created@odata.type"] = "Edm.DateTime";
                returned["odata.etag"] = After;
                await Task.CompletedTask;
                return Success(returned);
            });

        internal void CheckCalls(int creates, int reads, int missingResponses = 0)
        {
            Assert.AreEqual(creates, capturedCreates);
            Assert.AreEqual(creates + reads, Handler.Calls);
            Assert.AreEqual(creates + reads - missingResponses, Handler.ValidatedCalls);
            Assert.IsFalse(Handler.Pending);
            Factory.Verify(x => x.CreateClientAsync(It.Is<IEnumerable<DatabasePermissions>>(
                p => p.SequenceEqual(new[] { DatabasePermissions.Add })), Table, null, Token), Times.Exactly(creates));
            Factory.Verify(x => x.CreateClientAsync(It.Is<IEnumerable<DatabasePermissions>>(
                p => p.SequenceEqual(new[] { DatabasePermissions.Query })), Table, Partition, Token), Times.Exactly(reads));
            Factory.Verify(x => x.CreateClientAsync(It.IsAny<IEnumerable<DatabasePermissions>>(),
                It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Exactly(creates + reads));
        }

        internal static void AssertObservedFields(Dictionary<string, object> row, bool created)
        {
            Assert.AreEqual(Partition, row["PartitionKey"]);
            Assert.AreEqual(Record, row["RowKey"]);
            Assert.AreEqual(Value, row["FictionalPayload"]);
            Assert.IsFalse(row.ContainsKey("RegistrationPending"));
            Assert.IsFalse(row.ContainsKey("RegistrationID"));
            Assert.IsFalse(row.ContainsKey("User"));
            Assert.IsFalse(row.ContainsKey("Credentials"));
            Assert.IsFalse(row.ContainsKey("AttemptsLeft"));
            if (created)
            {
                Assert.IsInstanceOfType<DateTimeOffset>(row["Created"]);
                Assert.IsTrue(((DateTimeOffset)row["Created"]).EqualsExact(Created));
            }
            else Assert.IsFalse(row.ContainsKey("Created"));
        }

        public void Dispose()
        {
            Cancellation.Dispose();
            Handler.Dispose();
        }
    }

    [TestMethod]
    public async Task GenericCreateContractExplicitUtcCreationAndOmittedMarkersRequireFreshPointRead()
    {
        using GenericCreateContract fixture = new();
        fixture.ExpectCreate(withCreated: true, HttpStatusCode.NoContent);
        var acknowledgement = (await fixture.Repository.CreateAsync(
            [GenericCreateContract.Supplied(withCreated: true)], replaceIfExist: false, cancellationToken: fixture.Token)).Single();
        GenericCreateContract.AssertObservedFields(acknowledgement, created: true);
        // The generic mapper returns the supplied dictionary, not the
        // response ETag. A distinct exact observation is still necessary.
        Assert.IsFalse(acknowledgement.ContainsKey("ETag"));
        Assert.IsFalse(acknowledgement.ContainsKey(Niobium.Database.StorageTable.Constants.AzureTableETagKey));
        fixture.CheckCalls(1, 0);
        fixture.ExpectReadback();
        var row = await fixture.Repository.RetrieveAsync(GenericCreateContract.Partition, GenericCreateContract.Record,
            cancellationToken: fixture.Token);
        Assert.IsNotNull(row);
        GenericCreateContract.AssertObservedFields(row, created: true);
        Assert.AreEqual(After, row[Niobium.Database.StorageTable.Constants.AzureTableETagKey]);
        fixture.CheckCalls(1, 1);
    }

    [TestMethod]
    public async Task GenericCreateContractDoesNotSynthesizeUnprovidedCreationOrMarkers()
    {
        // A dictionary is not the current typed ITrackable model. This
        // independent fixture proves the mapper does not add a default date.
        using GenericCreateContract fixture = new();
        fixture.ExpectCreate(withCreated: false, HttpStatusCode.NoContent);
        var acknowledgement = (await fixture.Repository.CreateAsync(
            [GenericCreateContract.Supplied(withCreated: false)], replaceIfExist: false, cancellationToken: fixture.Token)).Single();
        GenericCreateContract.AssertObservedFields(acknowledgement, created: false);
        fixture.CheckCalls(1, 0);
    }

    [TestMethod]
    public async Task GenericCreateContractDuplicateAndUncertainResultsNeverRepeatOrAdopt()
    {
        foreach (var (status, code, kind, outcome) in new[]
        {
            (HttpStatusCode.Conflict, "EntityAlreadyExists", RepositoryFailureKind.AlreadyExists, RepositoryWriteOutcome.NotCommitted),
            (HttpStatusCode.ServiceUnavailable, "ServerBusy", RepositoryFailureKind.Unavailable, RepositoryWriteOutcome.PossiblyCommitted),
        })
        {
            using GenericCreateContract fixture = new();
            fixture.ExpectCreate(withCreated: true, status, code);
            var failure = await Assert.ThrowsAsync<RepositoryFailureException>(() => fixture.Repository.CreateAsync(
                [GenericCreateContract.Supplied(withCreated: true)], replaceIfExist: false, cancellationToken: fixture.Token));
            Assert.AreEqual(kind, failure.Kind);
            Assert.AreEqual(outcome, failure.WriteOutcome);
            fixture.CheckCalls(1, 0);
        }
    }

    [TestMethod]
    public async Task GenericCreateContractMissingResponseRemainsUncertainWithNoSecondOperation()
    {
        using GenericCreateContract fixture = new();
        fixture.ExpectCreate(withCreated: true, HttpStatusCode.NoContent, missingResponse: true);
        var failure = await Assert.ThrowsAsync<RepositoryFailureException>(() => fixture.Repository.CreateAsync(
            [GenericCreateContract.Supplied(withCreated: true)], replaceIfExist: false, cancellationToken: fixture.Token));
        Assert.AreEqual(RepositoryFailureKind.Unavailable, failure.Kind);
        Assert.AreEqual(RepositoryWriteOutcome.PossiblyCommitted, failure.WriteOutcome);
        fixture.CheckCalls(1, 0, missingResponses: 1);
    }

    // Ordinary absent delivery row only. The existing lifecycle selects
    // one key and receives predetermined invented scope and opaque values.
    // No User allocation, verification, account creation, binding or provider.
    private sealed class MissingDeliveryComposition : IDisposable
    {
        internal static readonly Guid Application = ExistingDeliveryComposition.Application;
        internal const string Mailbox = ExistingDeliveryComposition.Mailbox;
        internal static readonly DeliveredLoginKey SelectedKey = ExistingDeliveryComposition.SelectedKey;
        internal static readonly DateTimeOffset Start = ExistingDeliveryComposition.Start;
        internal static readonly DateTimeOffset Created = Start.AddSeconds(1);
        internal static readonly SuppliedDeliveredProof Supplied = ExistingDeliveryComposition.Supplied;
        internal static readonly string Replacement = DeliveredCredentialRepresentation.FromEstablished(
            Supplied.OperationId, Start, Start, 1, Start.AddMinutes(1), Supplied.ProtectedVerifier).Serialize();

        internal readonly Fixture Repository = new(SelectedKey);
        internal readonly Mock<IDeliveredLoginLifecycleStore> Store = new(MockBehavior.Strict);
        internal readonly Mock<IDeliveredLoginProofPolicy> Policy = new(MockBehavior.Strict);
        internal readonly Mock<IMessagingBroker<NotifyCommand>> Broker = new(MockBehavior.Strict);
        internal readonly CancellationTokenSource Cancellation = new();
        internal readonly ExistingDeliveryComposition.CompositionClock Clock = new();
        internal TOTPLoginLifecycle Flow { get; }
        internal CancellationToken Token => Cancellation.Token;
        private DeliveredLoginRead? first;

        internal MissingDeliveryComposition()
        {
            Store.Setup(x => x.ReadLoginAsync(SelectedKey, Token))
                .Returns(async () =>
                {
                    var observed = await Repository.Adapter.ReadLoginAsync(SelectedKey, Token);
                    first ??= observed;
                    return observed;
                });
            Store.Setup(x => x.CreateLoginAsync(SelectedKey, Replacement, 5, Created, Token))
                .Returns(() => Repository.Adapter.CreateLoginAsync(SelectedKey, first, Replacement, 5, Created, Token));
            Policy.Setup(x => x.ObserveExistingScope(Application)).Returns(LoginLifecycleScope.Admitted);
            Policy.Setup(x => x.AcquireIssuancePermit()).Returns(LoginLifecyclePermit.Granted);
            Policy.Setup(x => x.Establish(SelectedKey, Start))
                .Callback(() => Clock.Now = Created).Returns(Supplied);
            Flow = new(Store.Object, Policy.Object, new DeliveredNotificationChannel(Broker.Object, Clock),
                Clock, () => throw new InvalidOperationException("Ordinary delivery cannot allocate a User."));
        }

        internal void ExpectOriginal(string error = "EntityNotFound") =>
            Repository.ExpectRead(nameof(Login), SelectedKey, () => Failure(HttpStatusCode.NotFound, error));

        internal void ExpectCreate(HttpStatusCode status = HttpStatusCode.NoContent, string? error = null,
            bool lostResponse = false, Action? during = null) =>
            Repository.ExpectCreate(Replacement, 5, Created, status, error, lostResponse, during);

        internal static Dictionary<string, object> LoginRow()
        {
            var row = Row(SelectedKey);
            row["odata.etag"] = After;
            row["User@odata.type"] = "Edm.Guid"; row["User"] = Guid.Empty;
            row["Created@odata.type"] = "Edm.DateTime"; row["Created"] = Created;
            row["Credentials"] = Replacement; row["AttemptsLeft"] = 5;
            return row;
        }

        internal void ExpectRetained(Action<Dictionary<string, object>>? change = null, Action? during = null) =>
            Repository.ExpectRead(nameof(Login), SelectedKey, () =>
            {
                var row = LoginRow();
                change?.Invoke(row);
                during?.Invoke();
                return Success(row);
            });

        internal Task<AppLoginLifecycleResult> Request() => Flow.RequestEmailAsync(Application, Mailbox, Token);

        internal void VerifyCalls(int sdkCalls, int reads, int creates, int supplied, int sends, int lostResponses = 0)
        {
            Repository.AssertCalls(sdkCalls, lostResponses);
            Repository.Factory.Verify(f => f.CreateClientAsync(It.Is<IEnumerable<DatabasePermissions>>(
                p => p.SequenceEqual(new[] { DatabasePermissions.Add })), nameof(Login), null, Token), Times.Exactly(creates));
            Repository.Factory.Verify(f => f.CreateClientAsync(It.Is<IEnumerable<DatabasePermissions>>(
                p => p.SequenceEqual(new[] { DatabasePermissions.Query })), nameof(Login), SelectedKey.Partition, Token),
                Times.Exactly(sdkCalls - creates));
            Store.Verify(x => x.ReadLoginAsync(SelectedKey, Token), Times.Exactly(reads));
            Store.Verify(x => x.CreateLoginAsync(SelectedKey, Replacement, 5, Created, Token), Times.Exactly(creates));
            Store.VerifyNoOtherCalls();
            Policy.Verify(x => x.ObserveExistingScope(Application), Times.Once);
            Policy.Verify(x => x.AcquireIssuancePermit(), Times.Once);
            Policy.Verify(x => x.Establish(SelectedKey, Start), Times.Exactly(supplied));
            Policy.VerifyNoOtherCalls();
            Broker.Verify(x => x.EnqueueAsync(It.IsAny<IEnumerable<MessagingEntry<NotifyCommand>>>(), Token), Times.Exactly(sends));
            Broker.VerifyNoOtherCalls();
        }

        public void Dispose()
        {
            Cancellation.Dispose();
            Repository.Dispose();
        }
    }

    [TestMethod]
    public async Task OrdinaryCreateFacetRequiresExactPositiveMissingObservationAndSuppliedCreation()
    {
        using Fixture fixture = new(MissingDeliveryComposition.SelectedKey);
        var key = MissingDeliveryComposition.SelectedKey;
        var created = MissingDeliveryComposition.Created;
        fixture.ExpectRead(nameof(Login), key, () => Failure(HttpStatusCode.NotFound, "EntityNotFound"));
        var missing = await fixture.Adapter.ReadLoginAsync(key, default);
        Assert.AreEqual(LoginLifecycleReadOutcome.Missing, missing.Outcome);
        var invalid = new (DeliveredLoginRead? Absence, string Opaque, int Attempts, DateTimeOffset Created)[]
        {
            (null, Opaque, 5, created),
            (missing with { Requested = new(key.Partition, "other-fictional-row") }, Opaque, 5, created),
            (missing with { Outcome = LoginLifecycleReadOutcome.Unknown }, Opaque, 5, created),
            (missing with { Outcome = LoginLifecycleReadOutcome.Present }, Opaque, 5, created),
            (missing with { Snapshot = new(key, Before, LegacyGuidField.Present(Guid.Empty),
                LegacyPendingField.Missing, LegacyGuidField.Missing, true, Opaque, 5, ObservedCreatedAt: created) },
                Opaque, 5, created),
            (missing with { LegacySendObservation = new(LegacySendMetadataShape.Unresolved) }, Opaque, 5, created),
            (missing, "", 5, created), (missing, Opaque, 0, created),
            (missing, Opaque, 5, default), (missing, Opaque, 5, created.ToOffset(TimeSpan.FromHours(1))),
        };
        foreach (var item in invalid)
            Assert.AreEqual(LoginLifecycleWriteOutcome.Unknown, await fixture.Adapter.CreateLoginAsync(key,
                item.Absence, item.Opaque, item.Attempts, item.Created, default));
        fixture.Mode = false;
        Assert.AreEqual(LoginLifecycleWriteOutcome.Unknown, await fixture.Adapter.CreateLoginAsync(key, missing, Opaque, 5, created, default));
        fixture.Mode = true; fixture.Single = false;
        Assert.AreEqual(LoginLifecycleWriteOutcome.Unknown, await fixture.Adapter.CreateLoginAsync(key, missing, Opaque, 5, created, default));
        fixture.Single = true;
        using CancellationTokenSource cancelled = new();
        cancelled.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(() => fixture.Adapter.CreateLoginAsync(key, missing, Opaque, 5, created, cancelled.Token));
        fixture.AssertCalls(1);
        fixture.Factory.Verify(f => f.CreateClientAsync(It.Is<IEnumerable<DatabasePermissions>>(
            p => p.SequenceEqual(new[] { DatabasePermissions.Add })), nameof(Login), null, It.IsAny<CancellationToken>()), Times.Never);
    }

    [TestMethod]
    public async Task OrdinaryMissingDeliveryComposesActualSignedCreateReadbackAndOneCapturingChannel()
    {
        using MissingDeliveryComposition fixture = new();
        fixture.ExpectOriginal();
        fixture.ExpectCreate();
        fixture.ExpectRetained();
        fixture.ExpectRetained(during: () => fixture.Clock.Now = MissingDeliveryComposition.Start.AddMinutes(2));
        fixture.Broker.Setup(x => x.EnqueueAsync(It.IsAny<IEnumerable<MessagingEntry<NotifyCommand>>>(), fixture.Token))
            .Callback<IEnumerable<MessagingEntry<NotifyCommand>>, CancellationToken>((entries, token) =>
            {
                var entry = entries.Single();
                Assert.AreEqual(MissingDeliveryComposition.Supplied.OperationId, entry.ID);
                Assert.AreEqual(TimeSpan.FromMinutes(8), entry.TimeToLive);
                Assert.AreEqual(fixture.Token, token);
                Assert.IsNull(entry.Schedule);
                fixture.Repository.AssertCalls(4);
            }).Returns(Task.CompletedTask);
        var result = await fixture.Request();
        Assert.AreEqual(LoginLifecycleStatus.DeliveryAccepted, result.Status);
        Assert.IsNull(result.User);
        fixture.VerifyCalls(4, 2, 1, 1, 1);
    }

    [TestMethod]
    public async Task OrdinaryMissingDeliveryNeverCreatesFromUnknownOrAdoptsDuplicateOrUncertainInsert()
    {
        using (MissingDeliveryComposition fixture = new())
        {
            fixture.ExpectOriginal("TableNotFound");
            Assert.AreEqual(LoginLifecycleStatus.Unavailable, (await fixture.Request()).Status);
            fixture.VerifyCalls(1, 1, 0, 0, 0);
        }
        foreach (var (status, error, expected) in new[]
        {
            (HttpStatusCode.Conflict, "EntityAlreadyExists", LoginLifecycleStatus.Limited),
            (HttpStatusCode.ServiceUnavailable, "ServerBusy", LoginLifecycleStatus.Unavailable),
        })
        {
            using MissingDeliveryComposition fixture = new();
            fixture.ExpectOriginal();
            fixture.ExpectCreate(status, error);
            Assert.AreEqual(expected, (await fixture.Request()).Status);
            fixture.VerifyCalls(2, 1, 1, 1, 0);
        }
        using (MissingDeliveryComposition fixture = new())
        {
            fixture.ExpectOriginal();
            fixture.ExpectCreate(lostResponse: true);
            Assert.AreEqual(LoginLifecycleStatus.Unavailable, (await fixture.Request()).Status);
            fixture.VerifyCalls(2, 1, 1, 1, 0, lostResponses: 1);
        }
    }

    [TestMethod]
    public async Task OrdinaryMissingDeliveryRefusesIncompleteOrContradictoryCreateReadbackWithoutSending()
    {
        Action<Dictionary<string, object>>[] changes =
        [
            row => { row.Remove("User"); row.Remove("User@odata.type"); },
            row => row["User"] = FictionalUser,
            row => row["RegistrationPending"] = false,
            row => row["registrationPending"] = false,
            row => { row["RegistrationID"] = FictionalMarker; row["RegistrationID@odata.type"] = "Edm.Guid"; },
            row => { row.Remove("Created"); row.Remove("Created@odata.type"); },
            row => row["Created"] = MissingDeliveryComposition.Created.AddSeconds(1),
            row => row["Credentials"] = Opaque,
            row => row["AttemptsLeft"] = 4,
            row => row["Sends"] = 1,
            row => row["odata.etag"] = "*",
            row => row["RowKey"] = "other-fictional-row",
        ];
        foreach (var change in changes)
        {
            using MissingDeliveryComposition fixture = new();
            fixture.ExpectOriginal();
            fixture.ExpectCreate();
            fixture.ExpectRetained(change);
            Assert.AreEqual(LoginLifecycleStatus.Unavailable, (await fixture.Request()).Status);
            fixture.VerifyCalls(3, 1, 1, 1, 0);
        }
        using (MissingDeliveryComposition fixture = new())
        {
            fixture.ExpectOriginal();
            fixture.ExpectCreate();
            fixture.ExpectRetained();
            fixture.ExpectRetained(row => row["Created"] = MissingDeliveryComposition.Created.AddSeconds(1));
            Assert.AreEqual(LoginLifecycleStatus.Unavailable, (await fixture.Request()).Status);
            fixture.VerifyCalls(4, 2, 1, 1, 0);
        }
    }

    [TestMethod]
    public async Task OrdinaryMissingDeliveryCannotSendAfterExpiryOrQualificationDrift()
    {
        using (MissingDeliveryComposition fixture = new())
        {
            fixture.ExpectOriginal();
            fixture.ExpectCreate();
            fixture.ExpectRetained();
            fixture.ExpectRetained(during: () => fixture.Clock.Now = MissingDeliveryComposition.Start.AddMinutes(10));
            Assert.AreEqual(LoginLifecycleStatus.Unavailable, (await fixture.Request()).Status);
            fixture.VerifyCalls(4, 2, 1, 1, 0);
        }
        using (MissingDeliveryComposition fixture = new())
        {
            fixture.ExpectOriginal();
            fixture.ExpectCreate(during: () => fixture.Repository.Single = false);
            Assert.AreEqual(LoginLifecycleStatus.Unavailable, (await fixture.Request()).Status);
            fixture.VerifyCalls(2, 1, 1, 1, 0);
        }
    }

    [TestMethod]
    public async Task OrdinaryMissingDeliveryCallerCancellationAfterCreateNeverRepeatsOrSends()
    {
        using MissingDeliveryComposition fixture = new();
        fixture.ExpectOriginal();
        fixture.ExpectCreate();
        fixture.ExpectRetained(during: () => fixture.Cancellation.Cancel());
        var canceled = await Assert.ThrowsAsync<OperationCanceledException>(() => fixture.Request());
        Assert.AreEqual(fixture.Token, canceled.CancellationToken);
        fixture.VerifyCalls(3, 1, 1, 1, 0);
    }

    // Ordinary persistence pair only. The invented Login observation is
    // supplied as the already qualified consumed snapshot for these tests;
    // no lifecycle proof method, verifier, issuer or account authority runs.
    private sealed class OrdinaryUserLinkComposition : IDisposable
    {
        internal static readonly DeliveredLoginKey SelectedKey = MissingDeliveryComposition.SelectedKey;
        internal static readonly DeliveredLoginKey CandidateKey = new(
            User.BuildPartitionKey(FictionalUser), User.BuildRowKey(FictionalUser));
        internal static readonly DateTimeOffset LoginCreated = MissingDeliveryComposition.Start.AddDays(-1);
        internal static readonly DateTimeOffset UserCreated = MissingDeliveryComposition.Created;
        internal readonly Fixture Repository = new(SelectedKey);
        internal readonly CancellationTokenSource Cancellation = new();
        internal CancellationToken Token => Cancellation.Token;
        internal bool ExplicitFalse { get; init; }

        internal Dictionary<string, object> LoginRow(bool linked)
        {
            var row = Row(SelectedKey);
            row["odata.etag"] = linked ? After : Before;
            row["User@odata.type"] = "Edm.Guid"; row["User"] = linked ? FictionalUser : Guid.Empty;
            row["Created@odata.type"] = "Edm.DateTime"; row["Created"] = LoginCreated;
            row["Credentials"] = Opaque; row["AttemptsLeft"] = 0;
            if (ExplicitFalse) row["RegistrationPending"] = false;
            return row;
        }

        internal static Dictionary<string, object> UserRow()
        {
            var row = Row(CandidateKey);
            row["Disabled"] = false;
            row["Created@odata.type"] = "Edm.DateTime"; row["Created"] = UserCreated;
            return row;
        }

        internal async Task<DeliveredLoginSnapshot> ObserveOriginal()
        {
            Repository.ExpectRead(nameof(Login), SelectedKey, () => Success(LoginRow(linked: false)));
            var observed = await Repository.Adapter.ReadLoginAsync(SelectedKey, Token);
            Assert.AreEqual(LoginLifecycleReadOutcome.Present, observed.Outcome);
            Assert.IsNotNull(observed.Snapshot);
            return observed.Snapshot;
        }

        internal void ExpectUserCreate(HttpStatusCode status = HttpStatusCode.NoContent, string? error = null,
            bool lostResponse = false, Action? during = null) =>
            Repository.ExpectUserCreate(CandidateKey, UserCreated, status, error, lostResponse, during);

        internal void ExpectUserRead(Action<Dictionary<string, object>>? change = null, Action? during = null) =>
            Repository.ExpectRead(nameof(User), CandidateKey, () =>
            {
                var row = UserRow(); change?.Invoke(row); during?.Invoke(); return Success(row);
            });

        internal Task<LoginLifecycleWriteOutcome> Create(DeliveredLoginSnapshot expected) =>
            Repository.Adapter.CreateUserAsync(expected, FictionalUser, null, UserCreated, Token);

        internal async Task<(LoginLifecycleWriteOutcome Outcome, DeliveredUserRead User)> ConfirmedCreate(DeliveredLoginSnapshot expected)
        {
            ExpectUserCreate();
            ExpectUserRead();
            var result = await Create(expected);
            Assert.AreEqual(LoginLifecycleWriteOutcome.Confirmed, result);
            ExpectUserRead();
            var candidate = await Repository.Adapter.ReadUserAsync(FictionalUser, Token);
            Assert.AreEqual(LoginLifecycleReadOutcome.Present, candidate.Outcome);
            return (result, candidate);
        }

        internal void ExpectLink(HttpStatusCode status = HttpStatusCode.NoContent, string? error = null,
            bool lostResponse = false, Action? during = null) =>
            Repository.ExpectLink(FictionalUser, status, error, lostResponse, during);

        internal void ExpectLinkedRead(Action<Dictionary<string, object>>? change = null, Action? during = null) =>
            Repository.ExpectRead(nameof(Login), SelectedKey, () =>
            {
                var row = LoginRow(linked: true); change?.Invoke(row); during?.Invoke(); return Success(row);
            });

        internal Task<LoginLifecycleWriteOutcome> Link(DeliveredLoginSnapshot expected,
            LoginLifecycleWriteOutcome createOutcome, DeliveredUserRead observed) =>
            Repository.Adapter.LinkUserAsync(expected, FictionalUser, null, createOutcome, observed, UserCreated, Token);

        internal void VerifyCalls(int readsLogin, int createsUser, int readsUser, int links, int lostResponses = 0)
        {
            Repository.AssertCalls(readsLogin + createsUser + readsUser + links, lostResponses);
            Repository.Factory.Verify(f => f.CreateClientAsync(It.Is<IEnumerable<DatabasePermissions>>(
                p => p.SequenceEqual(new[] { DatabasePermissions.Add })), nameof(User), null, Token), Times.Exactly(createsUser));
            Repository.Factory.Verify(f => f.CreateClientAsync(It.Is<IEnumerable<DatabasePermissions>>(
                p => p.SequenceEqual(new[] { DatabasePermissions.Query })), nameof(User), CandidateKey.Partition, Token), Times.Exactly(readsUser));
            Repository.Factory.Verify(f => f.CreateClientAsync(It.Is<IEnumerable<DatabasePermissions>>(
                p => p.SequenceEqual(new[] { DatabasePermissions.Query })), nameof(Login), SelectedKey.Partition, Token), Times.Exactly(readsLogin));
            Repository.Factory.Verify(f => f.CreateClientAsync(It.Is<IEnumerable<DatabasePermissions>>(
                p => p.SequenceEqual(new[] { DatabasePermissions.Update })), nameof(Login), null, Token), Times.Exactly(links));
        }

        public void Dispose()
        {
            Cancellation.Dispose();
            Repository.Dispose();
        }
    }

    [TestMethod]
    public async Task OrdinaryUserLinkPairUsesCreateOnlyAndOriginalConditionalVersionWithSeparateReadbacks()
    {
        foreach (bool explicitFalse in new[] { false, true })
        {
            using OrdinaryUserLinkComposition fixture = new() { ExplicitFalse = explicitFalse };
            var original = await fixture.ObserveOriginal();
            var (creation, candidate) = await fixture.ConfirmedCreate(original);
            fixture.ExpectLink();
            fixture.ExpectLinkedRead();
            Assert.AreEqual(LoginLifecycleWriteOutcome.Confirmed, await fixture.Link(original, creation, candidate));
            // Separate owning observation only, not an authentication result.
            fixture.ExpectLinkedRead();
            var retained = await fixture.Repository.Adapter.ReadLoginAsync(OrdinaryUserLinkComposition.SelectedKey, fixture.Token);
            Assert.AreEqual(LoginLifecycleReadOutcome.Present, retained.Outcome);
            Assert.IsNotNull(retained.Snapshot);
            Assert.AreEqual(After, retained.Snapshot.Version);
            Assert.AreEqual(LegacyGuidField.Present(FictionalUser), retained.Snapshot.User);
            Assert.AreEqual(original.Pending, retained.Snapshot.Pending);
            Assert.AreEqual(original.Registration, retained.Snapshot.Registration);
            Assert.AreEqual(original.Credentials, retained.Snapshot.Credentials);
            Assert.AreEqual(original.AttemptsLeft, retained.Snapshot.AttemptsLeft);
            Assert.IsTrue(retained.Snapshot.ObservedCreatedAt!.Value.EqualsExact(OrdinaryUserLinkComposition.LoginCreated));
            fixture.ExpectUserRead();
            var finalUser = await fixture.Repository.Adapter.ReadUserAsync(FictionalUser, fixture.Token);
            Assert.AreEqual(FictionalUser, finalUser.UserId);
            Assert.IsFalse(finalUser.Disabled!.Value);
            Assert.IsTrue(finalUser.ObservedCreatedAt!.Value.EqualsExact(OrdinaryUserLinkComposition.UserCreated));
            fixture.VerifyCalls(3, 1, 3, 1);
        }
    }

    [TestMethod]
    public async Task OrdinaryUserCreateRefusesUnqualifiedOrLegacyShapeBeforeObtainingAdditionalClient()
    {
        using OrdinaryUserLinkComposition fixture = new();
        var original = await fixture.ObserveOriginal();
        var created = OrdinaryUserLinkComposition.UserCreated;
        DeliveredLoginSnapshot?[] invalid =
        [
            null, original with { Version = "*" },
            original with { User = LegacyGuidField.Missing },
            original with { User = LegacyGuidField.Present(FictionalMarker) },
            original with { Pending = LegacyPendingField.True },
            original with { Pending = LegacyPendingField.Unobserved },
            original with { Registration = LegacyGuidField.Present(FictionalMarker) },
            original with { CredentialsObserved = false },
            original with { Credentials = null }, original with { AttemptsLeft = 1 },
            original with { ObservedCreatedAt = default(DateTimeOffset) },
        ];
        foreach (var input in invalid)
            Assert.AreEqual(LoginLifecycleWriteOutcome.Unknown,
                await fixture.Repository.Adapter.CreateUserAsync(input, FictionalUser, null, created, fixture.Token));
        foreach (var (id, marker, creation) in new (Guid, Guid?, DateTimeOffset)[]
        {
            (Guid.Empty, null, created), (FictionalUser, FictionalMarker, created),
            (FictionalUser, Guid.Empty, created), (FictionalUser, null, default),
            (FictionalUser, null, created.ToOffset(TimeSpan.FromHours(1))),
        })
            Assert.AreEqual(LoginLifecycleWriteOutcome.Unknown,
                await fixture.Repository.Adapter.CreateUserAsync(original, id, marker, creation, fixture.Token));
        fixture.Repository.Single = false;
        Assert.AreEqual(LoginLifecycleWriteOutcome.Unknown, await fixture.Create(original));
        fixture.VerifyCalls(1, 0, 0, 0);
    }

    [TestMethod]
    public async Task OrdinaryUserCreateNeverAdoptsDuplicateOrUncertainInsert()
    {
        foreach (var (status, error, expected) in new[]
        {
            (HttpStatusCode.Conflict, "EntityAlreadyExists", LoginLifecycleWriteOutcome.Rejected),
            (HttpStatusCode.ServiceUnavailable, "ServerBusy", LoginLifecycleWriteOutcome.Unknown),
        })
        {
            using OrdinaryUserLinkComposition fixture = new();
            var original = await fixture.ObserveOriginal();
            fixture.ExpectUserCreate(status, error);
            Assert.AreEqual(expected, await fixture.Create(original));
            fixture.VerifyCalls(1, 1, 0, 0);
        }
        using (OrdinaryUserLinkComposition fixture = new())
        {
            var original = await fixture.ObserveOriginal();
            fixture.ExpectUserCreate(lostResponse: true);
            Assert.AreEqual(LoginLifecycleWriteOutcome.Unknown, await fixture.Create(original));
            fixture.VerifyCalls(1, 1, 0, 0, lostResponses: 1);
        }
    }

    [TestMethod]
    public async Task OrdinaryUserCreateNeedsPositiveExactCandidateReadback()
    {
        Action<Dictionary<string, object>>[] changes =
        [
            row => row.Remove("Disabled"), row => row["Disabled"] = true,
            row => row["RowKey"] = User.BuildRowKey(FictionalMarker),
            row => { row["RegistrationID@odata.type"] = "Edm.Guid"; row["RegistrationID"] = FictionalMarker; },
            row => { row.Remove("Created"); row.Remove("Created@odata.type"); },
            row => row["Created"] = OrdinaryUserLinkComposition.UserCreated.AddSeconds(1),
            row => row["odata.etag"] = "*",
        ];
        foreach (var change in changes)
        {
            using OrdinaryUserLinkComposition fixture = new();
            var original = await fixture.ObserveOriginal();
            fixture.ExpectUserCreate(); fixture.ExpectUserRead(change);
            Assert.AreEqual(LoginLifecycleWriteOutcome.Unknown, await fixture.Create(original));
            fixture.VerifyCalls(1, 1, 1, 0);
        }
    }

    [TestMethod]
    public async Task OrdinaryLinkRefusesUnconfirmedCreationWrongCandidateOrInvalidOriginalBeforeUpdate()
    {
        using OrdinaryUserLinkComposition fixture = new();
        var original = await fixture.ObserveOriginal();
        var (creation, candidate) = await fixture.ConfirmedCreate(original);
        foreach (var failed in new[] { LoginLifecycleWriteOutcome.Unknown, LoginLifecycleWriteOutcome.Rejected })
            Assert.AreEqual(LoginLifecycleWriteOutcome.Unknown, await fixture.Link(original, failed, candidate));
        DeliveredUserRead[] invalid =
        [
            candidate with { Requested = FictionalMarker },
            candidate with { UserId = FictionalMarker },
            candidate with { Outcome = LoginLifecycleReadOutcome.Unknown },
            candidate with { Disabled = null }, candidate with { Disabled = true },
            candidate with { Registration = LegacyGuidField.Present(FictionalMarker) },
            candidate with { ObservedCreatedAt = null },
            candidate with { ObservedCreatedAt = OrdinaryUserLinkComposition.UserCreated.AddSeconds(1) },
        ];
        foreach (var input in invalid)
            Assert.AreEqual(LoginLifecycleWriteOutcome.Unknown, await fixture.Link(original, creation, input));
        foreach (var input in new[]
        {
            original with { Version = "*" }, original with { User = LegacyGuidField.Present(FictionalMarker) },
            original with { Pending = LegacyPendingField.True }, original with { Registration = LegacyGuidField.Present(FictionalMarker) },
        })
            Assert.AreEqual(LoginLifecycleWriteOutcome.Unknown, await fixture.Link(input, creation, candidate));
        Assert.AreEqual(LoginLifecycleWriteOutcome.Unknown,
            await fixture.Repository.Adapter.LinkUserAsync(original, FictionalUser, FictionalMarker, creation,
                candidate, OrdinaryUserLinkComposition.UserCreated, fixture.Token));
        fixture.Repository.Mode = false;
        Assert.AreEqual(LoginLifecycleWriteOutcome.Unknown, await fixture.Link(original, creation, candidate));
        fixture.VerifyCalls(1, 1, 2, 0);
    }

    [TestMethod]
    public async Task OrdinaryLinkNeverReappliesOriginalTransitionAfterStaleOrUncertainWrite()
    {
        foreach (var (status, error, expected) in new[]
        {
            (HttpStatusCode.PreconditionFailed, "UpdateConditionNotSatisfied", LoginLifecycleWriteOutcome.Rejected),
            (HttpStatusCode.ServiceUnavailable, "ServerBusy", LoginLifecycleWriteOutcome.Unknown),
        })
        {
            using OrdinaryUserLinkComposition fixture = new();
            var original = await fixture.ObserveOriginal();
            var (creation, candidate) = await fixture.ConfirmedCreate(original);
            fixture.ExpectLink(status, error);
            Assert.AreEqual(expected, await fixture.Link(original, creation, candidate));
            fixture.VerifyCalls(1, 1, 2, 1);
        }
        using (OrdinaryUserLinkComposition fixture = new())
        {
            var original = await fixture.ObserveOriginal();
            var (creation, candidate) = await fixture.ConfirmedCreate(original);
            fixture.ExpectLink(lostResponse: true);
            Assert.AreEqual(LoginLifecycleWriteOutcome.Unknown, await fixture.Link(original, creation, candidate));
            fixture.VerifyCalls(1, 1, 2, 1, lostResponses: 1);
        }
    }

    [TestMethod]
    public async Task OrdinaryLinkRequiresChangedVersionAndPreservesExactOriginalObservedState()
    {
        Action<Dictionary<string, object>>[] changes =
        [
            row => row["odata.etag"] = Before, row => row["User"] = FictionalMarker,
            row => row["RegistrationPending"] = false,
            row => { row["RegistrationID@odata.type"] = "Edm.Guid"; row["RegistrationID"] = FictionalMarker; },
            row => row["Credentials"] = "other-fictional-opaque", row => row["AttemptsLeft"] = 1,
            row => row["Created"] = OrdinaryUserLinkComposition.LoginCreated.AddSeconds(1),
            row => { row.Remove("Created"); row.Remove("Created@odata.type"); },
        ];
        foreach (var change in changes)
        {
            using OrdinaryUserLinkComposition fixture = new();
            var original = await fixture.ObserveOriginal();
            var (creation, candidate) = await fixture.ConfirmedCreate(original);
            fixture.ExpectLink(); fixture.ExpectLinkedRead(change);
            Assert.AreEqual(LoginLifecycleWriteOutcome.Unknown, await fixture.Link(original, creation, candidate));
            fixture.VerifyCalls(2, 1, 2, 1);
        }
    }

    [TestMethod]
    public async Task OrdinaryUserLinkCallerCancellationOrFactoryDriftNeverConfirmsFurtherOperation()
    {
        using (OrdinaryUserLinkComposition fixture = new())
        {
            var original = await fixture.ObserveOriginal();
            fixture.ExpectUserCreate();
            fixture.ExpectUserRead(during: () => fixture.Cancellation.Cancel());
            var canceled = await Assert.ThrowsAsync<OperationCanceledException>(() => fixture.Create(original));
            Assert.AreEqual(fixture.Token, canceled.CancellationToken);
            fixture.VerifyCalls(1, 1, 1, 0);
        }
        using (OrdinaryUserLinkComposition fixture = new())
        {
            var original = await fixture.ObserveOriginal();
            var (creation, candidate) = await fixture.ConfirmedCreate(original);
            fixture.ExpectLink(during: () => fixture.Repository.Single = false);
            Assert.AreEqual(LoginLifecycleWriteOutcome.Unknown, await fixture.Link(original, creation, candidate));
            fixture.VerifyCalls(1, 1, 2, 1);
        }
        using (OrdinaryUserLinkComposition fixture = new())
        {
            var original = await fixture.ObserveOriginal();
            var (creation, candidate) = await fixture.ConfirmedCreate(original);
            fixture.ExpectLink();
            fixture.ExpectLinkedRead(during: () => fixture.Cancellation.Cancel());
            var canceled = await Assert.ThrowsAsync<OperationCanceledException>(() => fixture.Link(original, creation, candidate));
            Assert.AreEqual(fixture.Token, canceled.CancellationToken);
            fixture.VerifyCalls(2, 1, 2, 1);
        }
    }

    // The caller-supplied invented snapshot is the separately prequalified
    // fresh post-migration consumed observation, not an old credential or
    // legacy budget. This tests reservation persistence only; no proof,
    // migration preparation, User operation, link completion or authority.
    private sealed class LegacyReservationComposition : IDisposable
    {
        internal static readonly DeliveredLoginKey SelectedKey = MissingDeliveryComposition.SelectedKey;
        internal static readonly DateTimeOffset LoginCreated = OrdinaryUserLinkComposition.LoginCreated;
        internal readonly Fixture Repository = new(SelectedKey);
        internal readonly CancellationTokenSource Cancellation = new();
        internal CancellationToken Token => Cancellation.Token;

        internal static Dictionary<string, object> LoginRow(bool reserved)
        {
            var row = Row(SelectedKey);
            row["odata.etag"] = reserved ? After : Before;
            row["User@odata.type"] = "Edm.Guid"; row["User"] = reserved ? FictionalUser : Guid.Empty;
            row["RegistrationPending"] = true;
            row["RegistrationID@odata.type"] = "Edm.Guid"; row["RegistrationID"] = FictionalMarker;
            row["Created@odata.type"] = "Edm.DateTime"; row["Created"] = LoginCreated;
            row["Credentials"] = Opaque; row["AttemptsLeft"] = 0;
            return row;
        }

        internal async Task<DeliveredLoginSnapshot> ObserveOriginal()
        {
            Repository.ExpectRead(nameof(Login), SelectedKey, () => Success(LoginRow(reserved: false)));
            var observed = await Repository.Adapter.ReadLoginAsync(SelectedKey, Token);
            Assert.AreEqual(LoginLifecycleReadOutcome.Present, observed.Outcome);
            Assert.IsNotNull(observed.Snapshot);
            return observed.Snapshot;
        }

        internal void ExpectReserve(HttpStatusCode status = HttpStatusCode.NoContent, string? error = null,
            bool lostResponse = false, Action? during = null) =>
            Repository.ExpectLink(FictionalUser, status, error, lostResponse, during);

        internal void ExpectReservedRead(Action<Dictionary<string, object>>? change = null, Action? during = null) =>
            Repository.ExpectRead(nameof(Login), SelectedKey, () =>
            {
                var row = LoginRow(reserved: true);
                change?.Invoke(row); during?.Invoke(); return Success(row);
            });

        internal Task<LoginLifecycleWriteOutcome> Reserve(DeliveredLoginSnapshot? expected) =>
            Repository.Adapter.ReserveLegacyAsync(expected, FictionalUser, FictionalMarker, Token);

        internal void VerifyCalls(int reads, int reserves, int lostResponses = 0)
        {
            Repository.AssertCalls(reads + reserves, lostResponses);
            Repository.Factory.Verify(f => f.CreateClientAsync(It.Is<IEnumerable<DatabasePermissions>>(
                p => p.SequenceEqual(new[] { DatabasePermissions.Query })), nameof(Login), SelectedKey.Partition, Token), Times.Exactly(reads));
            Repository.Factory.Verify(f => f.CreateClientAsync(It.Is<IEnumerable<DatabasePermissions>>(
                p => p.SequenceEqual(new[] { DatabasePermissions.Update })), nameof(Login), null, Token), Times.Exactly(reserves));
        }

        public void Dispose()
        {
            Cancellation.Dispose();
            Repository.Dispose();
        }
    }

    [TestMethod]
    public async Task LegacyReservationUsesOriginalVersionUserOnlyMergeAndPreservesPendingMarker()
    {
        using LegacyReservationComposition fixture = new();
        var original = await fixture.ObserveOriginal();
        fixture.ExpectReserve();
        fixture.ExpectReservedRead();
        Assert.AreEqual(LoginLifecycleWriteOutcome.Confirmed, await fixture.Reserve(original));
        // Separate owning observation still describes a reservation, not
        // completed linkage, a User observation or a verified response.
        fixture.ExpectReservedRead();
        var retained = await fixture.Repository.Adapter.ReadLoginAsync(LegacyReservationComposition.SelectedKey, fixture.Token);
        Assert.AreEqual(LoginLifecycleReadOutcome.Present, retained.Outcome);
        Assert.IsNotNull(retained.Snapshot);
        Assert.AreEqual(After, retained.Snapshot.Version);
        Assert.AreEqual(LegacyGuidField.Present(FictionalUser), retained.Snapshot.User);
        Assert.AreEqual(LegacyPendingField.True, retained.Snapshot.Pending);
        Assert.AreEqual(LegacyGuidField.Present(FictionalMarker), retained.Snapshot.Registration);
        Assert.AreEqual(original.Credentials, retained.Snapshot.Credentials);
        Assert.AreEqual(0, retained.Snapshot.AttemptsLeft);
        Assert.IsTrue(retained.Snapshot.ObservedCreatedAt!.Value.EqualsExact(LegacyReservationComposition.LoginCreated));
        fixture.VerifyCalls(3, 1);
    }

    [TestMethod]
    public async Task LegacyReservationRefusesUnqualifiedWrongMarkerOrEarlierPreparationBeforeWrite()
    {
        using LegacyReservationComposition fixture = new();
        var original = await fixture.ObserveOriginal();
        DeliveredLoginSnapshot?[] invalid =
        [
            null, original with { Version = "*" },
            original with { User = LegacyGuidField.Missing }, original with { User = LegacyGuidField.Present(FictionalUser) },
            original with { Pending = LegacyPendingField.Missing }, original with { Pending = LegacyPendingField.False },
            original with { Pending = LegacyPendingField.Unobserved },
            original with { Registration = LegacyGuidField.Missing }, original with { Registration = LegacyGuidField.Present(Guid.Empty) },
            original with { Registration = LegacyGuidField.Present(FictionalUser) },
            original with { CredentialsObserved = false }, original with { Credentials = null },
            original with { AttemptsLeft = 1 }, original with { ObservedCreatedAt = default(DateTimeOffset) },
            original with { LegacyPreparation = new(original.Key, Before, LegacyBudgetEvidence.Unknown, null, 0, null) },
            original with { LegacyPreparation = new(original.Key, After, LegacyBudgetEvidence.Unknown, null, 0, null) },
        ];
        foreach (var input in invalid)
            Assert.AreEqual(LoginLifecycleWriteOutcome.Unknown, await fixture.Reserve(input));
        foreach (var (user, marker) in new[] { (Guid.Empty, FictionalMarker), (FictionalUser, Guid.Empty), (FictionalUser, FictionalUser) })
            Assert.AreEqual(LoginLifecycleWriteOutcome.Unknown, await fixture.Repository.Adapter.ReserveLegacyAsync(
                original, user, marker, fixture.Token));
        fixture.Repository.Mode = false;
        Assert.AreEqual(LoginLifecycleWriteOutcome.Unknown, await fixture.Reserve(original));
        fixture.Repository.Mode = true; fixture.Repository.Single = false;
        Assert.AreEqual(LoginLifecycleWriteOutcome.Unknown, await fixture.Reserve(original));
        fixture.VerifyCalls(1, 0);
    }

    [TestMethod]
    public async Task LegacyReservationNeverRepeatsOrUsesLaterVersionAfterStaleOrUncertainWrite()
    {
        foreach (var (status, error, expected) in new[]
        {
            (HttpStatusCode.PreconditionFailed, "UpdateConditionNotSatisfied", LoginLifecycleWriteOutcome.Rejected),
            (HttpStatusCode.ServiceUnavailable, "ServerBusy", LoginLifecycleWriteOutcome.Unknown),
        })
        {
            using LegacyReservationComposition fixture = new();
            var original = await fixture.ObserveOriginal();
            fixture.ExpectReserve(status, error);
            Assert.AreEqual(expected, await fixture.Reserve(original));
            fixture.VerifyCalls(1, 1);
        }
        using (LegacyReservationComposition fixture = new())
        {
            var original = await fixture.ObserveOriginal();
            fixture.ExpectReserve(lostResponse: true);
            Assert.AreEqual(LoginLifecycleWriteOutcome.Unknown, await fixture.Reserve(original));
            fixture.VerifyCalls(1, 1, lostResponses: 1);
        }
    }

    [TestMethod]
    public async Task LegacyReservationRequiresChangedVersionAndUnchangedExactPendingState()
    {
        Action<Dictionary<string, object>>[] changes =
        [
            row => row["odata.etag"] = Before, row => row["User"] = Guid.Empty,
            row => row["User"] = FictionalMarker, row => row["RegistrationPending"] = false,
            row => row.Remove("RegistrationPending"),
            row => { row.Remove("RegistrationID"); row.Remove("RegistrationID@odata.type"); },
            row => row["RegistrationID"] = FictionalUser,
            row => row["Credentials"] = "other-fictional-opaque", row => row["AttemptsLeft"] = 1,
            row => row["Created"] = LegacyReservationComposition.LoginCreated.AddSeconds(1),
            row => { row.Remove("Created"); row.Remove("Created@odata.type"); },
        ];
        foreach (var change in changes)
        {
            using LegacyReservationComposition fixture = new();
            var original = await fixture.ObserveOriginal();
            fixture.ExpectReserve(); fixture.ExpectReservedRead(change);
            Assert.AreEqual(LoginLifecycleWriteOutcome.Unknown, await fixture.Reserve(original));
            fixture.VerifyCalls(2, 1);
        }
    }

    [TestMethod]
    public async Task LegacyReservationCallerCancellationOrFactoryDriftNeverConfirms()
    {
        using (LegacyReservationComposition fixture = new())
        {
            var original = await fixture.ObserveOriginal();
            fixture.ExpectReserve(during: () => fixture.Repository.Single = false);
            Assert.AreEqual(LoginLifecycleWriteOutcome.Unknown, await fixture.Reserve(original));
            fixture.VerifyCalls(1, 1);
        }
        using (LegacyReservationComposition fixture = new())
        {
            var original = await fixture.ObserveOriginal();
            fixture.ExpectReserve();
            fixture.ExpectReservedRead(during: () => fixture.Cancellation.Cancel());
            var canceled = await Assert.ThrowsAsync<OperationCanceledException>(() => fixture.Reserve(original));
            Assert.AreEqual(fixture.Token, canceled.CancellationToken);
            fixture.VerifyCalls(2, 1);
        }
    }

    // The actual unregistered per-operation port, against the strict
    // nonforwarding signed fixture. All supplied values and prior
    // qualification are invented. No proof, account authority, issuer or
    // real provider is invoked by the persistence-sequence tests.
    private sealed class OperationStoreComposition : IDisposable
    {
        internal static readonly DeliveredLoginKey SelectedKey = MissingDeliveryComposition.SelectedKey;
        internal static readonly DeliveredLoginKey CandidateKey = OrdinaryUserLinkComposition.CandidateKey;
        internal static readonly DateTimeOffset Created = OrdinaryUserLinkComposition.LoginCreated;
        internal static readonly DateTimeOffset CandidateCreated = OrdinaryUserLinkComposition.UserCreated;
        internal const string Consumed = "fictional-supplied-post-write-opaque";
        internal const string Third = "W/\"fictional-third\"";
        internal const string Fourth = "W/\"fictional-fourth\"";
        internal readonly Fixture Repository = new(SelectedKey);
        internal readonly CancellationTokenSource Cancellation = new();
        internal CancellationToken Token => Cancellation.Token;
        internal IDeliveredLoginLifecycleStore Store { get; }

        internal OperationStoreComposition(LegacyIssuancePreparation? preparation = null) =>
            Store = new DeliveredLoginRepositoryStore(Repository.Adapter, Token, preparation);

        internal static Dictionary<string, object> LoginRow(string version, string opaque, int attempts,
            Guid user, LegacyPendingField pending, Guid? marker)
        {
            var row = Row(SelectedKey);
            row["odata.etag"] = version;
            row["User@odata.type"] = "Edm.Guid"; row["User"] = user;
            row["Created@odata.type"] = "Edm.DateTime"; row["Created"] = Created;
            row["Credentials"] = opaque; row["AttemptsLeft"] = attempts;
            if (pending == LegacyPendingField.True || pending == LegacyPendingField.False)
                row["RegistrationPending"] = pending == LegacyPendingField.True;
            if (marker is Guid registration)
            {
                row["RegistrationID@odata.type"] = "Edm.Guid"; row["RegistrationID"] = registration;
            }
            return row;
        }

        internal static Dictionary<string, object> UserRow(Guid? marker)
        {
            var row = Row(CandidateKey);
            row["Disabled"] = false;
            row["Created@odata.type"] = "Edm.DateTime"; row["Created"] = CandidateCreated;
            if (marker is Guid registration)
            {
                row["RegistrationID@odata.type"] = "Edm.Guid"; row["RegistrationID"] = registration;
            }
            return row;
        }

        internal void ExpectLogin(string version, string opaque, int attempts, Guid user,
            LegacyPendingField pending = LegacyPendingField.Missing, Guid? marker = null,
            Action<Dictionary<string, object>>? change = null) =>
            Repository.ExpectRead(nameof(Login), SelectedKey, () =>
            {
                var row = LoginRow(version, opaque, attempts, user, pending, marker);
                change?.Invoke(row); return Success(row);
            });

        internal void ExpectUser(Guid? marker = null, Action<Dictionary<string, object>>? change = null) =>
            Repository.ExpectRead(nameof(User), CandidateKey, () =>
            {
                var row = UserRow(marker); change?.Invoke(row); return Success(row);
            });

        internal void ExpectUserMissing(string code = "EntityNotFound") =>
            Repository.ExpectRead(nameof(User), CandidateKey, () => Failure(HttpStatusCode.NotFound, code));

        internal async Task<DeliveredLoginSnapshot> ConfirmedConsumedObservation(
            Guid user = default, LegacyPendingField pending = LegacyPendingField.Missing, Guid? marker = null)
        {
            ExpectLogin(Before, Opaque, 1, user, pending, marker);
            Assert.AreEqual(LoginLifecycleReadOutcome.Present, (await Store.ReadLoginAsync(SelectedKey, Token)).Outcome);
            Repository.ExpectWrite(HttpStatusCode.NoContent, After, expectedOpaque: Consumed, expectedAttempts: 0);
            ExpectLogin(After, Consumed, 0, user, pending, marker);
            Assert.AreEqual(LoginLifecycleWriteOutcome.Confirmed, await Store.WriteCredentialAsync(SelectedKey, Before, Consumed, 0, Token));
            ExpectLogin(After, Consumed, 0, user, pending, marker);
            var observed = await Store.ReadLoginAsync(SelectedKey, Token);
            Assert.AreEqual(LoginLifecycleReadOutcome.Present, observed.Outcome);
            Assert.IsNotNull(observed.Snapshot);
            return observed.Snapshot;
        }

        internal async Task ConfirmedCreate(DeliveredLoginSnapshot expected, Guid? marker)
        {
            Repository.ExpectUserCreate(CandidateKey, CandidateCreated, HttpStatusCode.NoContent, null, false, null, marker);
            ExpectUser(marker);
            Assert.AreEqual(LoginLifecycleWriteOutcome.Confirmed,
                await Store.CreateUserAsync(expected, FictionalUser, marker, CandidateCreated, Token));
        }

        internal async Task<DeliveredLoginSnapshot> ConfirmedReserve(DeliveredLoginSnapshot expected)
        {
            Repository.ExpectLink(FictionalUser, HttpStatusCode.NoContent, null, false, null, After, Third);
            ExpectLogin(Third, Consumed, 0, FictionalUser, LegacyPendingField.True, FictionalMarker);
            Assert.AreEqual(LoginLifecycleWriteOutcome.Confirmed, await Store.ReserveLegacyAsync(expected, FictionalUser, FictionalMarker, Token));
            ExpectLogin(Third, Consumed, 0, FictionalUser, LegacyPendingField.True, FictionalMarker);
            var observed = await Store.ReadLoginAsync(SelectedKey, Token);
            Assert.AreEqual(LoginLifecycleReadOutcome.Present, observed.Outcome);
            Assert.IsNotNull(observed.Snapshot);
            return observed.Snapshot;
        }

        internal void VerifyCalls(int count, int lost = 0) => Repository.AssertCalls(count, lost);
        public void Dispose() { Cancellation.Dispose(); Repository.Dispose(); }
    }

    [TestMethod]
    public async Task OperationStoreExistingOrdinaryMissingDeliveryFlowUsesCompletePortAndCapturingChannel()
    {
        using OperationStoreComposition fixture = new();
        var clock = new ExistingDeliveryComposition.CompositionClock();
        Mock<IDeliveredLoginProofPolicy> policy = new(MockBehavior.Strict);
        Mock<IMessagingBroker<NotifyCommand>> broker = new(MockBehavior.Strict);
        policy.Setup(x => x.ObserveExistingScope(MissingDeliveryComposition.Application)).Returns(LoginLifecycleScope.Admitted);
        policy.Setup(x => x.AcquireIssuancePermit()).Returns(LoginLifecyclePermit.Granted);
        policy.Setup(x => x.Establish(MissingDeliveryComposition.SelectedKey, MissingDeliveryComposition.Start))
            .Callback(() => clock.Now = MissingDeliveryComposition.Created).Returns(MissingDeliveryComposition.Supplied);
        var flow = new TOTPLoginLifecycle(fixture.Store, policy.Object, new DeliveredNotificationChannel(broker.Object, clock),
            clock, () => throw new InvalidOperationException("An invented delivery cannot allocate a User."));
        fixture.Repository.ExpectRead(nameof(Login), OperationStoreComposition.SelectedKey,
            () => Failure(HttpStatusCode.NotFound, "EntityNotFound"));
        fixture.Repository.ExpectCreate(MissingDeliveryComposition.Replacement, 5, MissingDeliveryComposition.Created,
            HttpStatusCode.NoContent, null, false, null);
        fixture.Repository.ExpectRead(nameof(Login), OperationStoreComposition.SelectedKey,
            () => Success(MissingDeliveryComposition.LoginRow()));
        fixture.Repository.ExpectRead(nameof(Login), OperationStoreComposition.SelectedKey,
            () => Success(MissingDeliveryComposition.LoginRow()));
        broker.Setup(x => x.EnqueueAsync(It.IsAny<IEnumerable<MessagingEntry<NotifyCommand>>>(), fixture.Token))
            .Callback<IEnumerable<MessagingEntry<NotifyCommand>>, CancellationToken>((entries, token) =>
            {
                Assert.AreEqual(MissingDeliveryComposition.Supplied.OperationId, entries.Single().ID);
                Assert.AreEqual(fixture.Token, token);
                fixture.VerifyCalls(4);
            }).Returns(Task.CompletedTask);
        var result = await flow.RequestEmailAsync(MissingDeliveryComposition.Application, MissingDeliveryComposition.Mailbox, fixture.Token);
        Assert.AreEqual(LoginLifecycleStatus.DeliveryAccepted, result.Status);
        Assert.IsNull(result.User);
        broker.Verify(x => x.EnqueueAsync(It.IsAny<IEnumerable<MessagingEntry<NotifyCommand>>>(), fixture.Token), Times.Once);
        broker.VerifyNoOtherCalls();
        policy.VerifyAll(); policy.VerifyNoOtherCalls();
        Assert.AreEqual(LoginLifecycleReadOutcome.Unknown, (await fixture.Store.ReadLoginAsync(OperationStoreComposition.SelectedKey, fixture.Token)).Outcome);
        fixture.VerifyCalls(4);
    }

    [TestMethod]
    public async Task OperationStoreOrdinaryCandidateCreateAndLinkRetainSameOperationEvidenceThroughFinalReads()
    {
        using OperationStoreComposition fixture = new();
        var original = await fixture.ConfirmedConsumedObservation();
        await fixture.ConfirmedCreate(original, null);
        fixture.ExpectUser();
        Assert.AreEqual(LoginLifecycleReadOutcome.Present, (await fixture.Store.ReadUserAsync(FictionalUser, fixture.Token)).Outcome);
        fixture.Repository.ExpectLink(FictionalUser, HttpStatusCode.NoContent, null, false, null, After, OperationStoreComposition.Third);
        fixture.ExpectLogin(OperationStoreComposition.Third, OperationStoreComposition.Consumed, 0, FictionalUser);
        Assert.AreEqual(LoginLifecycleWriteOutcome.Confirmed, await fixture.Store.LinkUserAsync(original, FictionalUser, null, fixture.Token));
        fixture.ExpectLogin(OperationStoreComposition.Third, OperationStoreComposition.Consumed, 0, FictionalUser);
        var retained = await fixture.Store.ReadLoginAsync(OperationStoreComposition.SelectedKey, fixture.Token);
        Assert.AreEqual(LegacyGuidField.Present(FictionalUser), retained.Snapshot!.User);
        Assert.AreEqual(OperationStoreComposition.Third, retained.Snapshot.Version);
        fixture.ExpectUser();
        Assert.AreEqual(LoginLifecycleReadOutcome.Present, (await fixture.Store.ReadUserAsync(FictionalUser, fixture.Token)).Outcome);
        Assert.AreEqual(LoginLifecycleWriteOutcome.Unknown, await fixture.Store.LinkUserAsync(original, FictionalUser, null, fixture.Token));
        fixture.VerifyCalls(11);
    }

    [TestMethod]
    public async Task OperationStoreReturningRowKeepsExactOriginalLinkedUserAndVersionWithoutMutationBeyondConsume()
    {
        using OperationStoreComposition fixture = new();
        var original = await fixture.ConfirmedConsumedObservation(FictionalUser);
        fixture.ExpectUser();
        Assert.AreEqual(LoginLifecycleReadOutcome.Present, (await fixture.Store.ReadUserAsync(FictionalUser, fixture.Token)).Outcome);
        fixture.ExpectLogin(After, OperationStoreComposition.Consumed, 0, FictionalUser);
        var retained = await fixture.Store.ReadLoginAsync(OperationStoreComposition.SelectedKey, fixture.Token);
        Assert.AreEqual(original.Version, retained.Snapshot!.Version);
        Assert.AreEqual(original.User, retained.Snapshot.User);
        fixture.VerifyCalls(6);
    }

    [TestMethod]
    public async Task OperationStoreLegacyReservationMissingCandidateAndCompletionPreserveOriginalEvidence()
    {
        using OperationStoreComposition fixture = new();
        var consumed = await fixture.ConfirmedConsumedObservation(Guid.Empty, LegacyPendingField.True, FictionalMarker);
        var reserved = await fixture.ConfirmedReserve(consumed);
        fixture.ExpectUserMissing();
        Assert.AreEqual(LoginLifecycleReadOutcome.Missing, (await fixture.Store.ReadUserAsync(FictionalUser, fixture.Token)).Outcome);
        await fixture.ConfirmedCreate(reserved, FictionalMarker);
        fixture.ExpectUser(FictionalMarker);
        Assert.AreEqual(LoginLifecycleReadOutcome.Present, (await fixture.Store.ReadUserAsync(FictionalUser, fixture.Token)).Outcome);
        fixture.Repository.ExpectLegacyCompletion(OperationStoreComposition.Third, OperationStoreComposition.Fourth);
        fixture.ExpectLogin(OperationStoreComposition.Fourth, OperationStoreComposition.Consumed, 0, FictionalUser,
            LegacyPendingField.False, FictionalMarker);
        Assert.AreEqual(LoginLifecycleWriteOutcome.Confirmed, await fixture.Store.LinkUserAsync(reserved, FictionalUser, FictionalMarker, fixture.Token));
        fixture.ExpectLogin(OperationStoreComposition.Fourth, OperationStoreComposition.Consumed, 0, FictionalUser,
            LegacyPendingField.False, FictionalMarker);
        var final = await fixture.Store.ReadLoginAsync(OperationStoreComposition.SelectedKey, fixture.Token);
        Assert.AreEqual(LegacyPendingField.False, final.Snapshot!.Pending);
        Assert.AreEqual(LegacyGuidField.Present(FictionalMarker), final.Snapshot.Registration);
        Assert.AreEqual(LegacyGuidField.Present(FictionalUser), final.Snapshot.User);
        fixture.ExpectUser(FictionalMarker);
        Assert.AreEqual(LoginLifecycleReadOutcome.Present, (await fixture.Store.ReadUserAsync(FictionalUser, fixture.Token)).Outcome);
        fixture.VerifyCalls(15);
    }

    [TestMethod]
    public async Task OperationStoreAlreadyReservedMatchingUserCompletesPendingWithoutCreatingAnotherUser()
    {
        using OperationStoreComposition fixture = new();
        var reserved = await fixture.ConfirmedConsumedObservation(FictionalUser, LegacyPendingField.True, FictionalMarker);
        fixture.ExpectUser(FictionalMarker);
        Assert.AreEqual(LoginLifecycleReadOutcome.Present, (await fixture.Store.ReadUserAsync(FictionalUser, fixture.Token)).Outcome);
        fixture.Repository.ExpectLegacyCompletion(After, OperationStoreComposition.Third);
        fixture.ExpectLogin(OperationStoreComposition.Third, OperationStoreComposition.Consumed, 0, FictionalUser,
            LegacyPendingField.False, FictionalMarker);
        Assert.AreEqual(LoginLifecycleWriteOutcome.Confirmed, await fixture.Store.LinkUserAsync(reserved, FictionalUser, FictionalMarker, fixture.Token));
        fixture.ExpectLogin(OperationStoreComposition.Third, OperationStoreComposition.Consumed, 0, FictionalUser,
            LegacyPendingField.False, FictionalMarker);
        Assert.AreEqual(LegacyPendingField.False, (await fixture.Store.ReadLoginAsync(OperationStoreComposition.SelectedKey, fixture.Token)).Snapshot!.Pending);
        fixture.ExpectUser(FictionalMarker);
        Assert.AreEqual(LoginLifecycleReadOutcome.Present, (await fixture.Store.ReadUserAsync(FictionalUser, fixture.Token)).Outcome);
        fixture.VerifyCalls(9);
    }

    [TestMethod]
    public async Task OperationStoreRefusesOrdinaryLinkWithoutSameOperationCandidateReadOrExactOriginal()
    {
        using (OperationStoreComposition fixture = new())
        {
            var original = await fixture.ConfirmedConsumedObservation();
            await fixture.ConfirmedCreate(original, null);
            Assert.AreEqual(LoginLifecycleWriteOutcome.Unknown, await fixture.Store.LinkUserAsync(original, FictionalUser, null, fixture.Token));
            fixture.VerifyCalls(6);
        }
        foreach (int alteration in new[] { 0, 1, 2 })
        {
            using OperationStoreComposition fixture = new();
            var original = await fixture.ConfirmedConsumedObservation();
            await fixture.ConfirmedCreate(original, null);
            fixture.ExpectUser();
            Assert.AreEqual(LoginLifecycleReadOutcome.Present, (await fixture.Store.ReadUserAsync(FictionalUser, fixture.Token)).Outcome);
            var supplied = alteration switch
            {
                0 => original with { Version = OperationStoreComposition.Third },
                1 => original with { ObservedCreatedAt = original.ObservedCreatedAt!.Value.ToOffset(TimeSpan.FromHours(1)) },
                _ => original,
            };
            Assert.AreEqual(LoginLifecycleWriteOutcome.Unknown,
                await fixture.Store.LinkUserAsync(supplied, alteration == 2 ? FictionalMarker : FictionalUser, null, fixture.Token));
            fixture.VerifyCalls(7);
        }
    }

    [TestMethod]
    public async Task OperationStoreFailedCreationDoesNotAdoptExistingUserOrAllowAnyAdditionalMutation()
    {
        using OperationStoreComposition fixture = new();
        var original = await fixture.ConfirmedConsumedObservation();
        fixture.Repository.ExpectUserCreate(OperationStoreComposition.CandidateKey, OperationStoreComposition.CandidateCreated,
            HttpStatusCode.Conflict, "EntityAlreadyExists", false, null);
        Assert.AreEqual(LoginLifecycleWriteOutcome.Rejected,
            await fixture.Store.CreateUserAsync(original, FictionalUser, null, OperationStoreComposition.CandidateCreated, fixture.Token));
        Assert.AreEqual(LoginLifecycleReadOutcome.Unknown, (await fixture.Store.ReadUserAsync(FictionalUser, fixture.Token)).Outcome);
        Assert.AreEqual(LoginLifecycleWriteOutcome.Unknown, await fixture.Store.LinkUserAsync(original, FictionalUser, null, fixture.Token));
        Assert.AreEqual(LoginLifecycleWriteOutcome.Unknown,
            await fixture.Store.CreateUserAsync(original, FictionalMarker, null, OperationStoreComposition.CandidateCreated, fixture.Token));
        fixture.VerifyCalls(5);
    }

    [TestMethod]
    public async Task OperationStoreLegacyWrongMarkerUnknownUserOrStaleCompletionStopsWithoutAdoption()
    {
        using (OperationStoreComposition fixture = new())
        {
            var reserved = await fixture.ConfirmedConsumedObservation(FictionalUser, LegacyPendingField.True, FictionalMarker);
            fixture.ExpectUser(FictionalUser);
            Assert.AreEqual(LoginLifecycleReadOutcome.Unknown, (await fixture.Store.ReadUserAsync(FictionalUser, fixture.Token)).Outcome);
            Assert.AreEqual(LoginLifecycleWriteOutcome.Unknown, await fixture.Store.LinkUserAsync(reserved, FictionalUser, FictionalMarker, fixture.Token));
            fixture.VerifyCalls(5);
        }
        using (OperationStoreComposition fixture = new())
        {
            var reserved = await fixture.ConfirmedConsumedObservation(FictionalUser, LegacyPendingField.True, FictionalMarker);
            fixture.ExpectUserMissing("TableNotFound");
            Assert.AreEqual(LoginLifecycleReadOutcome.Unknown, (await fixture.Store.ReadUserAsync(FictionalUser, fixture.Token)).Outcome);
            Assert.AreEqual(LoginLifecycleWriteOutcome.Unknown,
                await fixture.Store.CreateUserAsync(reserved, FictionalUser, FictionalMarker, OperationStoreComposition.CandidateCreated, fixture.Token));
            fixture.VerifyCalls(5);
        }
        using (OperationStoreComposition fixture = new())
        {
            var reserved = await fixture.ConfirmedConsumedObservation(FictionalUser, LegacyPendingField.True, FictionalMarker);
            fixture.ExpectUser(FictionalMarker);
            Assert.AreEqual(LoginLifecycleReadOutcome.Present, (await fixture.Store.ReadUserAsync(FictionalUser, fixture.Token)).Outcome);
            fixture.Repository.ExpectLegacyCompletion(After, OperationStoreComposition.Third, HttpStatusCode.PreconditionFailed, "UpdateConditionNotSatisfied");
            Assert.AreEqual(LoginLifecycleWriteOutcome.Rejected, await fixture.Store.LinkUserAsync(reserved, FictionalUser, FictionalMarker, fixture.Token));
            Assert.AreEqual(LoginLifecycleWriteOutcome.Unknown, await fixture.Store.LinkUserAsync(reserved, FictionalUser, FictionalMarker, fixture.Token));
            fixture.VerifyCalls(6);
        }
    }

    [TestMethod]
    public async Task OperationStoreOneCallerChosenFallbackOnlyAfterPositiveMissingAndNoCrossTokenUse()
    {
        using (OperationStoreComposition fixture = new())
        {
            using CancellationTokenSource other = new();
            Assert.AreEqual(LoginLifecycleReadOutcome.Unknown, (await fixture.Store.ReadLoginAsync(OperationStoreComposition.SelectedKey, other.Token)).Outcome);
            DeliveredLoginKey originalSpelling = new(OperationStoreComposition.SelectedKey.Partition, "invented@Example.INVALID");
            fixture.Repository.ExpectRead(nameof(Login), originalSpelling, () => Failure(HttpStatusCode.NotFound, "EntityNotFound"));
            Assert.AreEqual(LoginLifecycleReadOutcome.Missing, (await fixture.Store.ReadLoginAsync(originalSpelling, fixture.Token)).Outcome);
            fixture.Repository.ExpectRead(nameof(Login), OperationStoreComposition.SelectedKey, () => Failure(HttpStatusCode.NotFound, "EntityNotFound"));
            Assert.AreEqual(LoginLifecycleReadOutcome.Missing, (await fixture.Store.ReadLoginAsync(OperationStoreComposition.SelectedKey, fixture.Token)).Outcome);
            Assert.AreEqual(LoginLifecycleReadOutcome.Unknown, (await fixture.Store.ReadLoginAsync(originalSpelling, fixture.Token)).Outcome);
            fixture.VerifyCalls(2);
        }
        using (OperationStoreComposition fixture = new())
        {
            fixture.Repository.ExpectRead(nameof(Login), OperationStoreComposition.SelectedKey,
                () => Failure(HttpStatusCode.NotFound, "EntityNotFound"));
            Assert.AreEqual(LoginLifecycleReadOutcome.Missing, (await fixture.Store.ReadLoginAsync(OperationStoreComposition.SelectedKey, fixture.Token)).Outcome);
            DeliveredLoginKey differentMailbox = new(OperationStoreComposition.SelectedKey.Partition, "other@example.invalid");
            Assert.AreEqual(LoginLifecycleReadOutcome.Unknown, (await fixture.Store.ReadLoginAsync(differentMailbox, fixture.Token)).Outcome);
            fixture.VerifyCalls(1);
        }
        using (OperationStoreComposition fixture = new())
        {
            fixture.Repository.ExpectRead(nameof(Login), OperationStoreComposition.SelectedKey,
                () => Failure(HttpStatusCode.NotFound, "TableNotFound"));
            Assert.AreEqual(LoginLifecycleReadOutcome.Unknown, (await fixture.Store.ReadLoginAsync(OperationStoreComposition.SelectedKey, fixture.Token)).Outcome);
            DeliveredLoginKey alternate = new(OperationStoreComposition.SelectedKey.Partition, "other-invented-row");
            Assert.AreEqual(LoginLifecycleReadOutcome.Unknown, (await fixture.Store.ReadLoginAsync(alternate, fixture.Token)).Outcome);
            fixture.VerifyCalls(1);
        }
    }

    [TestMethod]
    public async Task OperationStoreSuppliedPositiveLegacyPreparationOnlyMatchesEarlierExactCompleteObservation()
    {
        DateTimeOffset start = MissingDeliveryComposition.Start.AddMinutes(-20);
        DateTimeOffset sent = start.AddMinutes(3);
        var preparation = new LegacyIssuancePreparation(OperationStoreComposition.SelectedKey, Before,
            LegacyBudgetEvidence.PreservedWindow, start, 2, sent.AddMinutes(1));
        void ExpectOld(OperationStoreComposition fixture, Action<Dictionary<string, object>>? change = null) =>
            fixture.ExpectLogin(Before, "fictional-opaque-old-representation", 0, Guid.Empty, LegacyPendingField.True, FictionalMarker,
                row =>
                {
                    row["WindowStart@odata.type"] = "Edm.DateTime"; row["WindowStart"] = start;
                    row["SentAt@odata.type"] = "Edm.DateTime"; row["SentAt"] = sent;
                    row["Sends"] = 2; row["EmailChallengeConsumed"] = false;
                    change?.Invoke(row);
                });

        using (OperationStoreComposition fixture = new(preparation))
        {
            ExpectOld(fixture);
            var old = await fixture.Store.ReadLoginAsync(OperationStoreComposition.SelectedKey, fixture.Token);
            Assert.AreEqual(LoginLifecycleReadOutcome.Present, old.Outcome);
            Assert.AreSame(preparation, old.Snapshot!.LegacyPreparation);
            fixture.Repository.ExpectWrite(HttpStatusCode.NoContent, After, expectedOpaque: Opaque, expectedAttempts: 5);
            fixture.ExpectLogin(After, Opaque, 5, Guid.Empty, LegacyPendingField.True, FictionalMarker);
            Assert.AreEqual(LoginLifecycleWriteOutcome.Confirmed,
                await fixture.Store.WriteCredentialAsync(OperationStoreComposition.SelectedKey, Before, Opaque, 5, fixture.Token));
            fixture.ExpectLogin(After, Opaque, 5, Guid.Empty, LegacyPendingField.True, FictionalMarker);
            var fresh = await fixture.Store.ReadLoginAsync(OperationStoreComposition.SelectedKey, fixture.Token);
            Assert.AreEqual(LoginLifecycleReadOutcome.Present, fresh.Outcome);
            Assert.IsNull(fresh.Snapshot!.LegacyPreparation);
            fixture.VerifyCalls(4);
        }
        foreach (var input in new[]
        {
            preparation with { Version = After }, preparation with { SendCount = 1 },
            preparation with { Key = new(OperationStoreComposition.SelectedKey.Partition, "other-invented-row") },
            preparation with { WindowStart = start.ToOffset(TimeSpan.FromHours(1)) },
            preparation with { ResendNotBefore = null },
            preparation with { Budget = LegacyBudgetEvidence.NoPriorSend, SendCount = 0, WindowStart = null, ResendNotBefore = null },
        })
        {
            using OperationStoreComposition fixture = new(input);
            ExpectOld(fixture);
            Assert.AreEqual(LoginLifecycleReadOutcome.Unknown, (await fixture.Store.ReadLoginAsync(OperationStoreComposition.SelectedKey, fixture.Token)).Outcome);
            fixture.VerifyCalls(1);
        }
        using (OperationStoreComposition fixture = new(preparation))
        {
            fixture.Repository.ExpectRead(nameof(Login), OperationStoreComposition.SelectedKey,
                () => Failure(HttpStatusCode.NotFound, "EntityNotFound"));
            Assert.AreEqual(LoginLifecycleReadOutcome.Unknown, (await fixture.Store.ReadLoginAsync(OperationStoreComposition.SelectedKey, fixture.Token)).Outcome);
            Assert.AreEqual(LoginLifecycleWriteOutcome.Unknown, await fixture.Store.CreateLoginAsync(
                OperationStoreComposition.SelectedKey, Opaque, 5, OperationStoreComposition.Created, fixture.Token));
            fixture.VerifyCalls(1);
        }
        foreach (Action<Dictionary<string, object>> change in new Action<Dictionary<string, object>>[]
        { row => row.Remove("Credentials"), row => row.Remove("Sends") })
        {
            using OperationStoreComposition fixture = new(preparation);
            ExpectOld(fixture, change);
            Assert.AreEqual(LoginLifecycleReadOutcome.Unknown, (await fixture.Store.ReadLoginAsync(OperationStoreComposition.SelectedKey, fixture.Token)).Outcome);
            fixture.VerifyCalls(1);
        }
    }

    [TestMethod]
    public async Task OperationStoreExistingOrdinaryDeliveryRetainsExactSelectedRowAndStopsAfterFinalRead()
    {
        using OperationStoreComposition fixture = new();
        var clock = new ExistingDeliveryComposition.CompositionClock();
        Mock<IDeliveredLoginProofPolicy> policy = new(MockBehavior.Strict);
        Mock<IMessagingBroker<NotifyCommand>> broker = new(MockBehavior.Strict);
        policy.Setup(x => x.ObserveExistingScope(ExistingDeliveryComposition.Application)).Returns(LoginLifecycleScope.Admitted);
        policy.Setup(x => x.AcquireIssuancePermit()).Returns(LoginLifecyclePermit.Granted);
        policy.Setup(x => x.Establish(ExistingDeliveryComposition.SelectedKey, ExistingDeliveryComposition.Start))
            .Returns(ExistingDeliveryComposition.Supplied);
        var flow = new TOTPLoginLifecycle(fixture.Store, policy.Object, new DeliveredNotificationChannel(broker.Object, clock),
            clock, () => throw new InvalidOperationException("An invented resend cannot allocate a User."));
        fixture.ExpectLogin(Before, ExistingDeliveryComposition.Prior, 3, FictionalUser, LegacyPendingField.False);
        fixture.Repository.ExpectWrite(HttpStatusCode.NoContent, After,
            expectedOpaque: ExistingDeliveryComposition.Replacement, expectedAttempts: 5);
        fixture.ExpectLogin(After, ExistingDeliveryComposition.Replacement, 5, FictionalUser, LegacyPendingField.False);
        fixture.ExpectLogin(After, ExistingDeliveryComposition.Replacement, 5, FictionalUser, LegacyPendingField.False);
        broker.Setup(x => x.EnqueueAsync(It.IsAny<IEnumerable<MessagingEntry<NotifyCommand>>>(), fixture.Token))
            .Callback<IEnumerable<MessagingEntry<NotifyCommand>>, CancellationToken>((entries, token) =>
            {
                Assert.AreEqual(ExistingDeliveryComposition.Supplied.OperationId, entries.Single().ID);
                fixture.VerifyCalls(4);
            }).Returns(Task.CompletedTask);
        var result = await flow.RequestEmailAsync(ExistingDeliveryComposition.Application, ExistingDeliveryComposition.Mailbox, fixture.Token);
        Assert.AreEqual(LoginLifecycleStatus.DeliveryAccepted, result.Status);
        Assert.IsNull(result.User);
        broker.Verify(x => x.EnqueueAsync(It.IsAny<IEnumerable<MessagingEntry<NotifyCommand>>>(), fixture.Token), Times.Once);
        broker.VerifyNoOtherCalls(); policy.VerifyAll(); policy.VerifyNoOtherCalls();
        Assert.AreEqual(LoginLifecycleReadOutcome.Unknown, (await fixture.Store.ReadLoginAsync(OperationStoreComposition.SelectedKey, fixture.Token)).Outcome);
        fixture.VerifyCalls(4);
    }

    [TestMethod]
    public async Task OperationStoreLegacyCandidateConflictsAndUncertainCreationNeverAdoptOrComplete()
    {
        foreach (var (status, code, lost, outcome) in new[]
        {
            (HttpStatusCode.Conflict, "EntityAlreadyExists", false, LoginLifecycleWriteOutcome.Rejected),
            (HttpStatusCode.ServiceUnavailable, "ServerBusy", false, LoginLifecycleWriteOutcome.Unknown),
            (HttpStatusCode.NoContent, "", true, LoginLifecycleWriteOutcome.Unknown),
        })
        {
            using OperationStoreComposition fixture = new();
            var reserved = await fixture.ConfirmedConsumedObservation(FictionalUser, LegacyPendingField.True, FictionalMarker);
            fixture.ExpectUserMissing();
            Assert.AreEqual(LoginLifecycleReadOutcome.Missing, (await fixture.Store.ReadUserAsync(FictionalUser, fixture.Token)).Outcome);
            fixture.Repository.ExpectUserCreate(OperationStoreComposition.CandidateKey, OperationStoreComposition.CandidateCreated,
                status, lost ? null : code, lost, null, FictionalMarker);
            Assert.AreEqual(outcome, await fixture.Store.CreateUserAsync(reserved, FictionalUser, FictionalMarker,
                OperationStoreComposition.CandidateCreated, fixture.Token));
            Assert.AreEqual(LoginLifecycleReadOutcome.Unknown, (await fixture.Store.ReadUserAsync(FictionalUser, fixture.Token)).Outcome);
            Assert.AreEqual(LoginLifecycleWriteOutcome.Unknown, await fixture.Store.LinkUserAsync(reserved, FictionalUser, FictionalMarker, fixture.Token));
            fixture.VerifyCalls(6, lost ? 1 : 0);
        }
    }

    [TestMethod]
    public async Task OperationStoreLegacyCompletionRefusesUncertainOrContradictoryReadbackAndStops()
    {
        using (OperationStoreComposition fixture = new())
        {
            var reserved = await fixture.ConfirmedConsumedObservation(FictionalUser, LegacyPendingField.True, FictionalMarker);
            fixture.ExpectUser(FictionalMarker);
            await fixture.Store.ReadUserAsync(FictionalUser, fixture.Token);
            fixture.Repository.ExpectLegacyCompletion(After, OperationStoreComposition.Third, lostResponse: true);
            Assert.AreEqual(LoginLifecycleWriteOutcome.Unknown, await fixture.Store.LinkUserAsync(reserved, FictionalUser, FictionalMarker, fixture.Token));
            Assert.AreEqual(LoginLifecycleReadOutcome.Unknown, (await fixture.Store.ReadLoginAsync(OperationStoreComposition.SelectedKey, fixture.Token)).Outcome);
            fixture.VerifyCalls(6, 1);
        }
        foreach (Action<Dictionary<string, object>> change in new Action<Dictionary<string, object>>[]
        {
            row => row["RegistrationPending"] = true, row => row["RegistrationID"] = FictionalUser,
            row => row["User"] = FictionalMarker, row => row["odata.etag"] = After,
            row => row["Created"] = OperationStoreComposition.Created.AddSeconds(1),
        })
        {
            using OperationStoreComposition fixture = new();
            var reserved = await fixture.ConfirmedConsumedObservation(FictionalUser, LegacyPendingField.True, FictionalMarker);
            fixture.ExpectUser(FictionalMarker);
            await fixture.Store.ReadUserAsync(FictionalUser, fixture.Token);
            fixture.Repository.ExpectLegacyCompletion(After, OperationStoreComposition.Third);
            fixture.ExpectLogin(OperationStoreComposition.Third, OperationStoreComposition.Consumed, 0, FictionalUser,
                LegacyPendingField.False, FictionalMarker, change);
            Assert.AreEqual(LoginLifecycleWriteOutcome.Unknown, await fixture.Store.LinkUserAsync(reserved, FictionalUser, FictionalMarker, fixture.Token));
            Assert.AreEqual(LoginLifecycleReadOutcome.Unknown, (await fixture.Store.ReadUserAsync(FictionalUser, fixture.Token)).Outcome);
            fixture.VerifyCalls(7);
        }
    }

    [TestMethod]
    public async Task OperationStoreFinalObservationsCannotBorrowLaterLoginVersionOrChangedUserCreation()
    {
        foreach (bool laterVersion in new[] { true, false })
        {
            using OperationStoreComposition fixture = new();
            await fixture.ConfirmedConsumedObservation(FictionalUser);
            fixture.ExpectUser();
            await fixture.Store.ReadUserAsync(FictionalUser, fixture.Token);
            fixture.ExpectLogin(laterVersion ? OperationStoreComposition.Third : After, OperationStoreComposition.Consumed, 0, FictionalUser,
                change: row => { if (!laterVersion) row["Sends"] = 1; });
            Assert.AreEqual(LoginLifecycleReadOutcome.Unknown, (await fixture.Store.ReadLoginAsync(OperationStoreComposition.SelectedKey, fixture.Token)).Outcome);
            fixture.VerifyCalls(6);
        }
        using (OperationStoreComposition fixture = new())
        {
            var original = await fixture.ConfirmedConsumedObservation();
            await fixture.ConfirmedCreate(original, null);
            fixture.ExpectUser();
            await fixture.Store.ReadUserAsync(FictionalUser, fixture.Token);
            fixture.Repository.ExpectLink(FictionalUser, HttpStatusCode.NoContent, null, false, null, After, OperationStoreComposition.Third);
            fixture.ExpectLogin(OperationStoreComposition.Third, OperationStoreComposition.Consumed, 0, FictionalUser);
            Assert.AreEqual(LoginLifecycleWriteOutcome.Confirmed, await fixture.Store.LinkUserAsync(original, FictionalUser, null, fixture.Token));
            fixture.ExpectLogin(OperationStoreComposition.Third, OperationStoreComposition.Consumed, 0, FictionalUser);
            Assert.AreEqual(LoginLifecycleReadOutcome.Present, (await fixture.Store.ReadLoginAsync(OperationStoreComposition.SelectedKey, fixture.Token)).Outcome);
            fixture.ExpectUser(change: row => row["Created"] = OperationStoreComposition.CandidateCreated.AddSeconds(1));
            Assert.AreEqual(LoginLifecycleReadOutcome.Unknown, (await fixture.Store.ReadUserAsync(FictionalUser, fixture.Token)).Outcome);
            fixture.VerifyCalls(11);
        }
    }

    [TestMethod]
    public async Task OperationStoreConcurrentOrCanceledCallCannotReuseOperationEvidence()
    {
        using (OperationStoreComposition fixture = new())
        {
            TaskCompletionSource<bool> entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
            TaskCompletionSource<bool> release = new(TaskCreationOptions.RunContinuationsAsynchronously);
            fixture.Repository.Handler.Expect(async (request, token) =>
            {
                Assert.AreEqual(HttpMethod.Get, request.Method);
                Assert.AreEqual("fixture.invalid", request.RequestUri!.Host);
                Assert.IsNull(request.Headers.Authorization);
                entered.SetResult(true);
                await release.Task.WaitAsync(TimeSpan.FromSeconds(3), token);
                return Failure(HttpStatusCode.NotFound, "EntityNotFound");
            });
            var first = fixture.Store.ReadLoginAsync(OperationStoreComposition.SelectedKey, fixture.Token);
            try
            {
                await entered.Task.WaitAsync(TimeSpan.FromSeconds(3));
                Assert.AreEqual(LoginLifecycleReadOutcome.Unknown, (await fixture.Store.ReadLoginAsync(OperationStoreComposition.SelectedKey, fixture.Token)).Outcome);
            }
            finally { release.TrySetResult(true); }
            Assert.AreEqual(LoginLifecycleReadOutcome.Missing, (await first).Outcome);
            fixture.VerifyCalls(1);
        }
        using (OperationStoreComposition fixture = new())
        {
            fixture.ExpectLogin(Before, Opaque, 1, Guid.Empty);
            Assert.AreEqual(LoginLifecycleReadOutcome.Present, (await fixture.Store.ReadLoginAsync(OperationStoreComposition.SelectedKey, fixture.Token)).Outcome);
            fixture.Repository.ExpectWrite(HttpStatusCode.NoContent, After, during: () => fixture.Cancellation.Cancel(),
                expectedOpaque: OperationStoreComposition.Consumed, expectedAttempts: 0);
            var canceled = await Assert.ThrowsAsync<OperationCanceledException>(() => fixture.Store.WriteCredentialAsync(
                OperationStoreComposition.SelectedKey, Before, OperationStoreComposition.Consumed, 0, fixture.Token));
            Assert.AreEqual(fixture.Token, canceled.CancellationToken);
            using CancellationTokenSource other = new();
            Assert.AreEqual(LoginLifecycleReadOutcome.Unknown,
                (await fixture.Store.ReadLoginAsync(OperationStoreComposition.SelectedKey, other.Token)).Outcome);
            fixture.VerifyCalls(2);
        }
    }

    [TestMethod]
    public async Task OperationStoreCreateRefusesLaterVersionEvenWhenAllNewRowFieldsMatch()
    {
        using OperationStoreComposition fixture = new();
        fixture.Repository.ExpectRead(nameof(Login), OperationStoreComposition.SelectedKey,
            () => Failure(HttpStatusCode.NotFound, "EntityNotFound"));
        Assert.AreEqual(LoginLifecycleReadOutcome.Missing,
            (await fixture.Store.ReadLoginAsync(OperationStoreComposition.SelectedKey, fixture.Token)).Outcome);
        fixture.Repository.ExpectCreate(MissingDeliveryComposition.Replacement, 5, MissingDeliveryComposition.Created,
            HttpStatusCode.NoContent, null, false, null);
        fixture.Repository.ExpectRead(nameof(Login), OperationStoreComposition.SelectedKey, () => Success(MissingDeliveryComposition.LoginRow()));
        Assert.AreEqual(LoginLifecycleWriteOutcome.Confirmed, await fixture.Store.CreateLoginAsync(
            OperationStoreComposition.SelectedKey, MissingDeliveryComposition.Replacement, 5, MissingDeliveryComposition.Created, fixture.Token));
        fixture.Repository.ExpectRead(nameof(Login), OperationStoreComposition.SelectedKey, () =>
        {
            var later = MissingDeliveryComposition.LoginRow();
            later["odata.etag"] = OperationStoreComposition.Third;
            return Success(later);
        });
        Assert.AreEqual(LoginLifecycleReadOutcome.Unknown,
            (await fixture.Store.ReadLoginAsync(OperationStoreComposition.SelectedKey, fixture.Token)).Outcome);
        Assert.AreEqual(LoginLifecycleWriteOutcome.Unknown, await fixture.Store.CreateLoginAsync(
            OperationStoreComposition.SelectedKey, MissingDeliveryComposition.Replacement, 5, MissingDeliveryComposition.Created, fixture.Token));
        fixture.VerifyCalls(4);
    }

    [TestMethod]
    public async Task OperationStoreCredentialMutationRequiresFirstExactReadbackVersionAndMetadata()
    {
        foreach (bool laterVersion in new[] { true, false })
        {
            using OperationStoreComposition fixture = new();
            fixture.ExpectLogin(Before, Opaque, 1, Guid.Empty);
            var initial = await fixture.Store.ReadLoginAsync(OperationStoreComposition.SelectedKey, fixture.Token);
            fixture.Repository.ExpectWrite(HttpStatusCode.NoContent, After, expectedOpaque: OperationStoreComposition.Consumed, expectedAttempts: 0);
            fixture.ExpectLogin(After, OperationStoreComposition.Consumed, 0, Guid.Empty);
            Assert.AreEqual(LoginLifecycleWriteOutcome.Confirmed, await fixture.Store.WriteCredentialAsync(
                OperationStoreComposition.SelectedKey, Before, OperationStoreComposition.Consumed, 0, fixture.Token));
            fixture.ExpectLogin(laterVersion ? OperationStoreComposition.Third : After, OperationStoreComposition.Consumed, 0, Guid.Empty,
                change: row => { if (!laterVersion) row["Sends"] = 1; });
            Assert.AreEqual(LoginLifecycleReadOutcome.Unknown,
                (await fixture.Store.ReadLoginAsync(OperationStoreComposition.SelectedKey, fixture.Token)).Outcome);
            var supplied = initial.Snapshot! with
            {
                Version = OperationStoreComposition.Third, Credentials = OperationStoreComposition.Consumed, AttemptsLeft = 0,
            };
            Assert.AreEqual(LoginLifecycleWriteOutcome.Unknown, await fixture.Store.CreateUserAsync(supplied,
                FictionalUser, null, OperationStoreComposition.CandidateCreated, fixture.Token));
            fixture.VerifyCalls(4);
        }
    }

    [TestMethod]
    public async Task OperationStoreReservationRefusesLaterSameFieldVersionBeforeCandidateOperation()
    {
        using OperationStoreComposition fixture = new();
        var consumed = await fixture.ConfirmedConsumedObservation(Guid.Empty, LegacyPendingField.True, FictionalMarker);
        fixture.Repository.ExpectLink(FictionalUser, HttpStatusCode.NoContent, null, false, null, After, OperationStoreComposition.Third);
        fixture.ExpectLogin(OperationStoreComposition.Third, OperationStoreComposition.Consumed, 0, FictionalUser,
            LegacyPendingField.True, FictionalMarker);
        Assert.AreEqual(LoginLifecycleWriteOutcome.Confirmed, await fixture.Store.ReserveLegacyAsync(
            consumed, FictionalUser, FictionalMarker, fixture.Token));
        fixture.ExpectLogin(OperationStoreComposition.Fourth, OperationStoreComposition.Consumed, 0, FictionalUser,
            LegacyPendingField.True, FictionalMarker);
        Assert.AreEqual(LoginLifecycleReadOutcome.Unknown,
            (await fixture.Store.ReadLoginAsync(OperationStoreComposition.SelectedKey, fixture.Token)).Outcome);
        Assert.AreEqual(LoginLifecycleReadOutcome.Unknown, (await fixture.Store.ReadUserAsync(FictionalUser, fixture.Token)).Outcome);
        fixture.VerifyCalls(7);
    }

    [TestMethod]
    public async Task OperationStoreOrdinaryAndLegacyCompletionRefuseLaterSameFieldVersion()
    {
        using (OperationStoreComposition fixture = new())
        {
            var original = await fixture.ConfirmedConsumedObservation();
            await fixture.ConfirmedCreate(original, null);
            fixture.ExpectUser();
            await fixture.Store.ReadUserAsync(FictionalUser, fixture.Token);
            fixture.Repository.ExpectLink(FictionalUser, HttpStatusCode.NoContent, null, false, null, After, OperationStoreComposition.Third);
            fixture.ExpectLogin(OperationStoreComposition.Third, OperationStoreComposition.Consumed, 0, FictionalUser);
            Assert.AreEqual(LoginLifecycleWriteOutcome.Confirmed, await fixture.Store.LinkUserAsync(original, FictionalUser, null, fixture.Token));
            fixture.ExpectLogin(OperationStoreComposition.Fourth, OperationStoreComposition.Consumed, 0, FictionalUser);
            Assert.AreEqual(LoginLifecycleReadOutcome.Unknown,
                (await fixture.Store.ReadLoginAsync(OperationStoreComposition.SelectedKey, fixture.Token)).Outcome);
            Assert.AreEqual(LoginLifecycleReadOutcome.Unknown, (await fixture.Store.ReadUserAsync(FictionalUser, fixture.Token)).Outcome);
            fixture.VerifyCalls(10);
        }
        using (OperationStoreComposition fixture = new())
        {
            var reserved = await fixture.ConfirmedConsumedObservation(FictionalUser, LegacyPendingField.True, FictionalMarker);
            fixture.ExpectUser(FictionalMarker);
            await fixture.Store.ReadUserAsync(FictionalUser, fixture.Token);
            fixture.Repository.ExpectLegacyCompletion(After, OperationStoreComposition.Third);
            fixture.ExpectLogin(OperationStoreComposition.Third, OperationStoreComposition.Consumed, 0, FictionalUser,
                LegacyPendingField.False, FictionalMarker);
            Assert.AreEqual(LoginLifecycleWriteOutcome.Confirmed,
                await fixture.Store.LinkUserAsync(reserved, FictionalUser, FictionalMarker, fixture.Token));
            fixture.ExpectLogin(OperationStoreComposition.Fourth, OperationStoreComposition.Consumed, 0, FictionalUser,
                LegacyPendingField.False, FictionalMarker);
            Assert.AreEqual(LoginLifecycleReadOutcome.Unknown,
                (await fixture.Store.ReadLoginAsync(OperationStoreComposition.SelectedKey, fixture.Token)).Outcome);
            Assert.AreEqual(LoginLifecycleReadOutcome.Unknown, (await fixture.Store.ReadUserAsync(FictionalUser, fixture.Token)).Outcome);
            fixture.VerifyCalls(8);
        }
    }

    // Test-only nullness check for the strictly invented operation object.
    // No values are logged, returned, compared or exported by this helper.
    private static bool HasInventedOperationEvidence(IDeliveredLoginLifecycleStore store)
    {
        string[] fields = ["initial", "selected", "original", "retained", "retainedObservation", "confirmedMutationRead",
            "preparation", "writtenOpaque", "userObservation", "creation"];
        foreach (var field in fields)
        {
            var member = typeof(DeliveredLoginRepositoryStore).GetField(field,
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            Assert.IsNotNull(member);
            if (member.GetValue(store) is not null) return true;
        }
        return false;
    }

    [TestMethod]
    public async Task OperationStoreCanceledIdleEntryRetiresEvidenceBeforeReturningCallerCancellation()
    {
        using OperationStoreComposition fixture = new();
        fixture.ExpectLogin(Before, Opaque, 1, Guid.Empty);
        Assert.AreEqual(LoginLifecycleReadOutcome.Present,
            (await fixture.Store.ReadLoginAsync(OperationStoreComposition.SelectedKey, fixture.Token)).Outcome);
        Assert.IsTrue(HasInventedOperationEvidence(fixture.Store));
        fixture.Cancellation.Cancel();
        var canceled = await Assert.ThrowsAsync<OperationCanceledException>(() =>
            fixture.Store.ReadLoginAsync(OperationStoreComposition.SelectedKey, fixture.Token));
        Assert.AreEqual(fixture.Token, canceled.CancellationToken);
        Assert.IsFalse(HasInventedOperationEvidence(fixture.Store));
        fixture.VerifyCalls(1);
    }

    [TestMethod]
    public async Task OperationStoreCanceledConcurrentEntryNeverClearsEvidenceOwnedByInFlightCall()
    {
        using OperationStoreComposition fixture = new();
        DeliveredLoginKey spelling = new(OperationStoreComposition.SelectedKey.Partition, "invented@Example.INVALID");
        fixture.Repository.ExpectRead(nameof(Login), spelling, () => Failure(HttpStatusCode.NotFound, "EntityNotFound"));
        Assert.AreEqual(LoginLifecycleReadOutcome.Missing, (await fixture.Store.ReadLoginAsync(spelling, fixture.Token)).Outcome);
        TaskCompletionSource<bool> entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource<bool> release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Repository.Handler.Expect(async (request, _) =>
        {
            Assert.AreEqual(HttpMethod.Get, request.Method);
            Assert.AreEqual("fixture.invalid", request.RequestUri!.Host);
            Assert.IsNull(request.Headers.Authorization);
            entered.SetResult(true);
            // Deliberately hold only this nonforwarding local fixture; the
            // in-flight owner retains its evidence until its own finally.
            await release.Task.WaitAsync(TimeSpan.FromSeconds(3));
            return Failure(HttpStatusCode.NotFound, "EntityNotFound");
        });
        var first = fixture.Store.ReadLoginAsync(OperationStoreComposition.SelectedKey, fixture.Token);
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(3));
            Assert.IsTrue(HasInventedOperationEvidence(fixture.Store));
            fixture.Cancellation.Cancel();
            var refused = await Assert.ThrowsAsync<OperationCanceledException>(() =>
                fixture.Store.ReadLoginAsync(OperationStoreComposition.SelectedKey, fixture.Token));
            Assert.AreEqual(fixture.Token, refused.CancellationToken);
            Assert.IsFalse(first.IsCompleted);
            Assert.IsTrue(HasInventedOperationEvidence(fixture.Store));
        }
        finally { release.TrySetResult(true); }
        var canceled = await Assert.ThrowsAsync<OperationCanceledException>(() => first);
        Assert.AreEqual(fixture.Token, canceled.CancellationToken);
        Assert.IsFalse(HasInventedOperationEvidence(fixture.Store));
        fixture.VerifyCalls(2);
    }

    // Already-linked ordinary row only. All proof/check dispositions are
    // predetermined invented observations; there is no verifier, issuer,
    // real account, actual audit, delivery, registration or provider.
    // Actual unregistered lifecycle + concrete operation-local port; only
    // predetermined invented dispositions and non-forwarding SDK responses.
    // The strict channel has no expected call, and no authority is established.
    private sealed class OwningPortSequence : IDisposable
    {
        internal static readonly Guid Application = ExistingDeliveryComposition.Application;
        internal static readonly DateTimeOffset Start = ExistingDeliveryComposition.Start;
        private const string Operation = "fictional-prior-operation";
        private const string InventedInput = "012345";
        private static readonly string InventedVerifier = new('A', 64);
        private static readonly string Prior = ExistingDeliveryComposition.Prior;
        private static readonly string Consumed = DeliveredCredentialRepresentation.FromEstablished(
            Operation, Start.AddMinutes(-3), ExistingDeliveryComposition.Window, 2, null, null).Serialize();

        internal readonly OperationStoreComposition Port = new();
        internal readonly Mock<IDeliveredLoginProofPolicy> Proof = new(MockBehavior.Strict);
        internal readonly Mock<IDeliveredLoginChannel> Channel = new(MockBehavior.Strict);
        internal readonly Mock<IExistingAppLoginChecks> Checks = new(MockBehavior.Strict);
        internal readonly ExistingDeliveryComposition.CompositionClock Clock = new();
        internal readonly List<string> CheckOrder = [];
        private readonly TOTPLoginLifecycle lifecycle;
        internal int Allocations { get; private set; }
        private int proofCalls;
        internal CancellationToken Token => Port.Token;

        internal OwningPortSequence(bool allocate = false)
        {
            Clock.Now = OperationStoreComposition.CandidateCreated;
            Proof.Setup(x => x.ObserveExistingScope(Application)).Returns(LoginLifecycleScope.Admitted);
            lifecycle = new(Port.Store, Proof.Object, Channel.Object, Clock, () =>
            {
                Assert.IsTrue(allocate, "The invented case must not allocate another candidate.");
                Allocations++;
                Assert.AreEqual(1, Allocations);
                return FictionalUser;
            });
        }

        internal void ExpectDisposition(LoginLifecycleProof disposition, Action? during = null)
        {
            Proof.Setup(x => x.Check(OperationStoreComposition.SelectedKey, Operation, InventedInput, InventedVerifier))
                .Returns(() =>
                {
                    Assert.AreEqual(1, Port.Repository.Handler.Calls);
                    proofCalls++;
                    during?.Invoke();
                    return disposition;
                });
        }

        internal void ExpectPrior(Guid user = default, LegacyPendingField pending = LegacyPendingField.Missing,
            Guid? marker = null) => Port.ExpectLogin(Before, Prior, 3, user, pending, marker);

        internal void ExpectConsumed(Guid user = default, LegacyPendingField pending = LegacyPendingField.Missing,
            Guid? marker = null, string version = After, Action<Dictionary<string, object>>? change = null) =>
            Port.ExpectLogin(version, Consumed, 0, user, pending, marker, change);

        internal void ExpectConfirmedConsume(Guid user = default, LegacyPendingField pending = LegacyPendingField.Missing,
            Guid? marker = null)
        {
            ExpectPrior(user, pending, marker);
            ExpectConsumeMerge();
            ExpectConsumed(user, pending, marker);
            ExpectConsumed(user, pending, marker);
        }

        internal void ExpectConsumeMerge() =>
            Port.Repository.ExpectWrite(HttpStatusCode.NoContent, After, expectedOpaque: Consumed, expectedAttempts: 0);

        internal void ExpectCandidateCreation(Guid? marker = null)
        {
            Port.Repository.ExpectUserCreate(OperationStoreComposition.CandidateKey,
                OperationStoreComposition.CandidateCreated, HttpStatusCode.NoContent, null, false, null, marker);
            Port.ExpectUser(marker);
            Port.ExpectUser(marker);
        }

        internal void ExpectOrdinaryFirstUse()
        {
            ExpectConfirmedConsume();
            ExpectCandidateCreation();
            Port.Repository.ExpectLink(FictionalUser, HttpStatusCode.NoContent, null, false, null,
                After, OperationStoreComposition.Third);
            ExpectConsumed(FictionalUser, version: OperationStoreComposition.Third);
            ExpectConsumed(FictionalUser, version: OperationStoreComposition.Third);
            Port.ExpectUser();
        }

        internal void ExpectOrdinaryReturning()
        {
            ExpectConfirmedConsume(FictionalUser);
            Port.ExpectUser();
            ExpectConsumed(FictionalUser);
        }

        internal void ExpectAlreadyReserved(bool missingUser)
        {
            ExpectConfirmedConsume(FictionalUser, LegacyPendingField.True, FictionalMarker);
            if (missingUser)
            {
                Port.ExpectUserMissing();
                ExpectCandidateCreation(FictionalMarker);
            }
            else
                Port.ExpectUser(FictionalMarker);
            Port.Repository.ExpectLegacyCompletion(After, OperationStoreComposition.Third);
            ExpectConsumed(FictionalUser, LegacyPendingField.False, FictionalMarker, OperationStoreComposition.Third);
            ExpectConsumed(FictionalUser, LegacyPendingField.False, FictionalMarker, OperationStoreComposition.Third);
            Port.ExpectUser(FictionalMarker);
        }

        internal Task<AppLoginLifecycleResult> Verify() =>
            lifecycle.VerifyEmailAsync(Application, ExistingDeliveryComposition.Mailbox, InventedInput, Token);

        internal async Task<AppLoginCandidateResult> Evaluate(int sdkCalls, AppLoginAuditOutcome audit)
        {
            Checks.Setup(x => x.ObserveAppAsync(Application, Token)).Returns(() =>
            {
                Assert.AreEqual(0, Port.Repository.Handler.Calls);
                CheckOrder.Add("app");
                return Task.FromResult(new AppLoginScopeObservation(Application, AppLoginCheckOutcome.Confirmed));
            });
            Checks.Setup(x => x.ObserveActiveUserAsync(Application, FictionalUser, Token)).Returns(() =>
            {
                Port.VerifyCalls(sdkCalls);
                CheckOrder.Add("active");
                return Task.FromResult(new AppLoginSubjectObservation(Application, FictionalUser, AppLoginCheckOutcome.Confirmed));
            });
            Checks.Setup(x => x.ObserveCurrentPolicyAsync(Application, FictionalUser, Token)).Returns(() =>
            {
                CheckOrder.Add("policy");
                return Task.FromResult(new AppLoginPolicyObservation(Application, FictionalUser,
                    AppLoginPolicyOutcome.PrimaryPermitted, AppLoginEnrollmentEvidence.UnsupportedOrNotEnrolled));
            });
            Checks.Setup(x => x.CompleteExistingAuditAsync(Application, FictionalUser, Token)).Returns(() =>
            {
                CheckOrder.Add("audit");
                return Task.FromResult(new AppLoginAuditObservation(Application, FictionalUser, audit));
            });
            using var body = JsonDocument.Parse(JsonSerializer.Serialize(new
            {
                logins = new[] { new { loginKind = "email", identity = ExistingDeliveryComposition.Mailbox, credential = InventedInput } },
            }));
            return await new AppLoginCoordinator(lifecycle, Checks.Object).EvaluateInteractiveAsync(Application, body.RootElement, Token);
        }

        internal static void AssertLifecycle(AppLoginLifecycleResult result, LoginLifecycleStatus status)
        {
            Assert.AreEqual(status, result.Status);
            if (status == LoginLifecycleStatus.VerifiedUserCandidate)
            {
                Assert.AreEqual(FictionalUser, result.User);
                Assert.IsNotNull(result.EstablishedWindow);
                Assert.AreEqual(Operation, result.EstablishedWindow.OperationId);
                Assert.AreEqual(Start.AddMinutes(-3), result.EstablishedWindow.OriginalIssuedAt);
                Assert.AreEqual(Start.AddMinutes(7), result.EstablishedWindow.Deadline);
            }
            else
            {
                Assert.IsNull(result.User);
                Assert.IsNull(result.EstablishedWindow);
            }
        }

        internal void AssertCalls(int sdkCalls, int suppliedProof, int allocations, bool coordinator = false)
        {
            Port.VerifyCalls(sdkCalls);
            Assert.AreEqual(suppliedProof, proofCalls);
            Assert.AreEqual(allocations, Allocations);
            Proof.Verify(x => x.ObserveExistingScope(Application), Times.Once);
            Proof.Verify(x => x.Check(OperationStoreComposition.SelectedKey, Operation, InventedInput, InventedVerifier),
                Times.Exactly(suppliedProof));
            Proof.VerifyNoOtherCalls();
            Channel.VerifyNoOtherCalls();
            if (coordinator)
            {
                CollectionAssert.AreEqual(new[] { "app", "active", "policy", "audit" }, CheckOrder.ToArray());
                Checks.VerifyAll();
            }
            Checks.VerifyNoOtherCalls();
        }

        internal void ExpectReplay(Guid user = default) => ExpectConsumed(user, version: Before);
        internal void ExpectMismatchMerge()
        {
            Port.Repository.ExpectWrite(HttpStatusCode.NoContent, After, expectedOpaque: Prior, expectedAttempts: 2);
            Port.ExpectLogin(After, Prior, 2, Guid.Empty);
        }
        internal void ExpectFailedConsume(HttpStatusCode status, string error) =>
            Port.Repository.ExpectWrite(status, After, error, expectedOpaque: Consumed, expectedAttempts: 0);

        // The operation-local instance is never reused after the owning call,
        // including an early negative with no terminal port method.
        public void Dispose() => Port.Dispose();
    }

    [TestMethod]
    public async Task OwningPortSequenceOrdinaryFirstUseRequiresAllElevenExactPersistenceObservations()
    {
        using OwningPortSequence fixture = new(allocate: true);
        fixture.ExpectDisposition(LoginLifecycleProof.Match);
        fixture.ExpectOrdinaryFirstUse();
        OwningPortSequence.AssertLifecycle(await fixture.Verify(), LoginLifecycleStatus.VerifiedUserCandidate);
        fixture.AssertCalls(11, 1, 1);
    }

    [TestMethod]
    public async Task OwningPortSequenceReturningCandidateNeverAllocatesOrChangesItsLink()
    {
        using OwningPortSequence fixture = new();
        fixture.ExpectDisposition(LoginLifecycleProof.Match);
        fixture.ExpectOrdinaryReturning();
        OwningPortSequence.AssertLifecycle(await fixture.Verify(), LoginLifecycleStatus.VerifiedUserCandidate);
        fixture.AssertCalls(6, 1, 0);
    }

    [TestMethod]
    public async Task OwningPortSequenceFreshReservedLegacyRowCompletesOnlyAfterMatchingUserEvidence()
    {
        foreach (bool missingUser in new[] { false, true })
        {
            using OwningPortSequence fixture = new();
            // A synthetic already-current opaque representation; not old proof
            // interpretation, historical eligibility or a migration preparation.
            fixture.ExpectDisposition(LoginLifecycleProof.Match);
            fixture.ExpectAlreadyReserved(missingUser);
            OwningPortSequence.AssertLifecycle(await fixture.Verify(), LoginLifecycleStatus.VerifiedUserCandidate);
            fixture.AssertCalls(missingUser ? 12 : 9, 1, 0);
        }
    }

    [TestMethod]
    public async Task OwningPortSequenceFreshUnreservedLegacyRowRetainsMarkerAndFinishesOriginalReservation()
    {
        using OwningPortSequence fixture = new(allocate: true);
        fixture.ExpectDisposition(LoginLifecycleProof.Match);
        fixture.ExpectConfirmedConsume(pending: LegacyPendingField.True, marker: FictionalMarker);
        fixture.Port.Repository.ExpectLink(FictionalUser, HttpStatusCode.NoContent, null, false, null,
            After, OperationStoreComposition.Third);
        fixture.ExpectConsumed(FictionalUser, LegacyPendingField.True, FictionalMarker, OperationStoreComposition.Third);
        fixture.ExpectConsumed(FictionalUser, LegacyPendingField.True, FictionalMarker, OperationStoreComposition.Third);
        fixture.Port.ExpectUserMissing();
        fixture.ExpectCandidateCreation(FictionalMarker);
        fixture.Port.Repository.ExpectLegacyCompletion(OperationStoreComposition.Third, OperationStoreComposition.Fourth);
        fixture.ExpectConsumed(FictionalUser, LegacyPendingField.False, FictionalMarker, OperationStoreComposition.Fourth);
        fixture.ExpectConsumed(FictionalUser, LegacyPendingField.False, FictionalMarker, OperationStoreComposition.Fourth);
        fixture.Port.ExpectUser(FictionalMarker);
        OwningPortSequence.AssertLifecycle(await fixture.Verify(), LoginLifecycleStatus.VerifiedUserCandidate);
        fixture.AssertCalls(15, 1, 1);
    }

    [TestMethod]
    public async Task OwningPortSequenceReplayExpiryOrUnknownDispositionNeverStartsPersistence()
    {
        using (OwningPortSequence replay = new())
        {
            replay.ExpectReplay(FictionalUser);
            OwningPortSequence.AssertLifecycle(await replay.Verify(), LoginLifecycleStatus.Denied);
            replay.AssertCalls(1, 0, 0);
        }
        using (OwningPortSequence expired = new())
        {
            expired.Clock.Now = OwningPortSequence.Start.AddMinutes(7);
            expired.ExpectPrior(FictionalUser);
            OwningPortSequence.AssertLifecycle(await expired.Verify(), LoginLifecycleStatus.Denied);
            expired.AssertCalls(1, 0, 0);
        }
        using (OwningPortSequence unknown = new())
        {
            unknown.ExpectPrior();
            unknown.ExpectDisposition(LoginLifecycleProof.Unknown);
            OwningPortSequence.AssertLifecycle(await unknown.Verify(), LoginLifecycleStatus.Unavailable);
            unknown.AssertCalls(1, 1, 0);
        }
    }

    [TestMethod]
    public async Task OwningPortSequenceInventedMismatchOnlyRecordsOneConditionalDecrement()
    {
        using OwningPortSequence fixture = new();
        fixture.ExpectPrior();
        fixture.ExpectDisposition(LoginLifecycleProof.Mismatch);
        fixture.ExpectMismatchMerge();
        OwningPortSequence.AssertLifecycle(await fixture.Verify(), LoginLifecycleStatus.Denied);
        fixture.AssertCalls(3, 1, 0);
    }

    [TestMethod]
    public async Task OwningPortSequenceStaleOrUnknownConsumeStopsWithoutCandidateOrRetry()
    {
        foreach (var (status, error, outcome) in new[]
        {
            (HttpStatusCode.PreconditionFailed, "UpdateConditionNotSatisfied", LoginLifecycleStatus.Denied),
            (HttpStatusCode.ServiceUnavailable, "ServerBusy", LoginLifecycleStatus.Unavailable)
        })
        {
            using OwningPortSequence fixture = new();
            fixture.ExpectDisposition(LoginLifecycleProof.Match);
            fixture.ExpectPrior();
            fixture.ExpectFailedConsume(status, error);
            OwningPortSequence.AssertLifecycle(await fixture.Verify(), outcome);
            fixture.AssertCalls(2, 1, 0);
        }
    }

    [TestMethod]
    public async Task OwningPortSequenceRefusesLaterVersionAndMissingOrWrongUserWithoutAdoption()
    {
        using (OwningPortSequence later = new())
        {
            later.ExpectPrior();
            later.ExpectDisposition(LoginLifecycleProof.Match);
            // The first positive readback is not replaceable by a later version.
            // Use the same fixture's exact consume expectation up to that read.
            later.ExpectConsumeMerge();
            later.ExpectConsumed();
            later.ExpectConsumed(version: OperationStoreComposition.Third);
            OwningPortSequence.AssertLifecycle(await later.Verify(), LoginLifecycleStatus.Unavailable);
            later.AssertCalls(4, 1, 0);
        }
        using (OwningPortSequence missing = new())
        {
            missing.ExpectDisposition(LoginLifecycleProof.Match);
            missing.ExpectConfirmedConsume(FictionalUser);
            missing.Port.ExpectUserMissing();
            OwningPortSequence.AssertLifecycle(await missing.Verify(), LoginLifecycleStatus.Denied);
            missing.AssertCalls(5, 1, 0);
        }
        using (OwningPortSequence wrongMarker = new())
        {
            wrongMarker.ExpectDisposition(LoginLifecycleProof.Match);
            wrongMarker.ExpectConfirmedConsume(FictionalUser, LegacyPendingField.True, FictionalMarker);
            wrongMarker.Port.ExpectUser();
            OwningPortSequence.AssertLifecycle(await wrongMarker.Verify(), LoginLifecycleStatus.Unavailable);
            wrongMarker.AssertCalls(5, 1, 0);
        }
    }

    [TestMethod]
    public async Task OwningPortSequenceFinalLinkOrUserEvidenceAndDeadlineCannotBeBorrowed()
    {
        foreach (int failure in new[] { 0, 1, 2 })
        {
            using OwningPortSequence fixture = new(allocate: true);
            fixture.ExpectDisposition(LoginLifecycleProof.Match);
            fixture.ExpectConfirmedConsume();
            fixture.ExpectCandidateCreation();
            fixture.Port.Repository.ExpectLink(FictionalUser, HttpStatusCode.NoContent, null, false, null,
                After, OperationStoreComposition.Third);
            fixture.ExpectConsumed(FictionalUser, version: OperationStoreComposition.Third);
            fixture.ExpectConsumed(FictionalUser,
                version: failure == 0 ? OperationStoreComposition.Fourth : OperationStoreComposition.Third);
            if (failure != 0)
            {
                fixture.Port.ExpectUser(change: row =>
                {
                    if (failure == 1) row["Created"] = OperationStoreComposition.CandidateCreated.AddSeconds(1);
                    else fixture.Clock.Now = OwningPortSequence.Start.AddMinutes(7);
                });
            }
            OwningPortSequence.AssertLifecycle(await fixture.Verify(), LoginLifecycleStatus.Unavailable);
            fixture.AssertCalls(failure == 0 ? 10 : 11, 1, 1);
        }
    }

    [TestMethod]
    public async Task OwningPortSequenceCancellationAfterInventedDispositionPreventsAnyWrite()
    {
        using OwningPortSequence fixture = new();
        fixture.ExpectPrior();
        fixture.ExpectDisposition(LoginLifecycleProof.Match, fixture.Port.Cancellation.Cancel);
        var canceled = await Assert.ThrowsExactlyAsync<OperationCanceledException>(() => fixture.Verify());
        Assert.AreEqual(fixture.Token, canceled.CancellationToken);
        fixture.AssertCalls(1, 1, 0);
    }

    [TestMethod]
    public async Task OwningPortSequenceCoordinatorChecksAppBeforeStoreAndLaterExistingChecksBeforeInternalCandidate()
    {
        foreach (var audit in new[] { AppLoginAuditOutcome.RequiredWriteConfirmed, AppLoginAuditOutcome.Refused })
        {
            using OwningPortSequence fixture = new(allocate: true);
            fixture.ExpectDisposition(LoginLifecycleProof.Match);
            fixture.ExpectOrdinaryFirstUse();
            var result = await fixture.Evaluate(11, audit);
            ReturningCandidateComposition.AssertCandidate(result, audit == AppLoginAuditOutcome.RequiredWriteConfirmed
                ? AppLoginCandidateOutcome.InteractiveCandidate : AppLoginCandidateOutcome.Unavailable);
            fixture.AssertCalls(11, 1, 1, coordinator: true);
        }
    }

    private sealed class ReturningCandidateComposition : IDisposable
    {
        private const string PriorOperation = "fictional-prior-operation";
        private const string InventedInput = "012345";
        private static readonly string InventedVerifier = new('A', 64);
        private static readonly Guid Application = ExistingDeliveryComposition.Application;
        private static readonly DateTimeOffset Start = ExistingDeliveryComposition.Start;
        private static readonly DateTimeOffset Created = ExistingDeliveryComposition.Created;
        private static readonly DateTimeOffset Window = ExistingDeliveryComposition.Window;
        private static readonly DeliveredLoginKey SelectedKey = ExistingDeliveryComposition.SelectedKey;
        private static readonly DeliveredLoginKey UserKey =
            new(User.BuildPartitionKey(FictionalUser), User.BuildRowKey(FictionalUser));
        private static readonly string Consumed = DeliveredCredentialRepresentation.FromEstablished(
            PriorOperation, Start.AddMinutes(-3), Window, 2, null, null).Serialize();

        internal readonly Fixture Repository = new(SelectedKey);
        internal readonly Mock<IDeliveredLoginLifecycleStore> Store = new(MockBehavior.Strict);
        internal readonly Mock<IDeliveredLoginProofPolicy> Proof = new(MockBehavior.Strict);
        internal readonly Mock<IDeliveredLoginChannel> Channel = new(MockBehavior.Strict);
        internal readonly Mock<IExistingAppLoginChecks> Checks = new(MockBehavior.Strict);
        internal readonly CancellationTokenSource Cancellation = new();
        internal readonly ExistingDeliveryComposition.CompositionClock Clock = new();
        internal readonly List<string> Observations = [];
        private readonly AppLoginCoordinator coordinator;
        internal CancellationToken Token => Cancellation.Token;

        internal ReturningCandidateComposition()
        {
            Store.Setup(x => x.ReadLoginAsync(SelectedKey, Token))
                .Returns(() => Repository.Adapter.ReadLoginAsync(SelectedKey, Token));
            Store.Setup(x => x.WriteCredentialAsync(SelectedKey, Before, Consumed, 0, Token))
                .Returns(() => Repository.Adapter.WriteCredentialAsync(SelectedKey, Before, Consumed, 0, Token));
            Store.Setup(x => x.ReadUserAsync(FictionalUser, Token))
                .Returns(() => Repository.Adapter.ReadUserAsync(FictionalUser, Token));
            Proof.Setup(x => x.ObserveExistingScope(Application)).Returns(LoginLifecycleScope.Admitted);
            Proof.Setup(x => x.Check(SelectedKey, PriorOperation, InventedInput, InventedVerifier)).Returns(() =>
            {
                // Only the initial exact invented read can precede the
                // supplied fake disposition. No real verifier is invoked.
                Assert.AreEqual(1, Repository.Handler.Calls);
                return LoginLifecycleProof.Match;
            });
            Checks.Setup(x => x.ObserveAppAsync(Application, Token)).Returns(() =>
            {
                Assert.AreEqual(0, Repository.Handler.Calls);
                Observations.Add("app");
                return Task.FromResult(new AppLoginScopeObservation(Application, AppLoginCheckOutcome.Confirmed));
            });
            TOTPLoginLifecycle flow = new(Store.Object, Proof.Object, Channel.Object, Clock,
                () => throw new InvalidOperationException("Returning candidate fixture cannot allocate a User."));
            coordinator = new(flow, Checks.Object);
        }

        private static Dictionary<string, object> OrdinaryLogin(bool consumed)
        {
            var row = Row(SelectedKey);
            row["odata.etag"] = consumed ? After : Before;
            row["User@odata.type"] = "Edm.Guid"; row["User"] = FictionalUser;
            row["RegistrationPending"] = false;
            row["Created@odata.type"] = "Edm.DateTime"; row["Created"] = Created;
            row["Credentials"] = consumed ? Consumed : ExistingDeliveryComposition.Prior;
            row["AttemptsLeft"] = consumed ? 0 : 3;
            return row;
        }

        internal void ExpectOriginal() => Repository.ExpectRead(nameof(Login), SelectedKey, () => Success(OrdinaryLogin(false)));
        internal void ExpectMerge(HttpStatusCode status = HttpStatusCode.NoContent, string? error = null) =>
            Repository.ExpectWrite(status, After, error, expectedOpaque: Consumed, expectedAttempts: 0);
        internal void ExpectConsumed() => Repository.ExpectRead(nameof(Login), SelectedKey, () => Success(OrdinaryLogin(true)));
        internal void ExpectActiveUser(bool disabled = false) => Repository.ExpectRead(nameof(User), UserKey, () =>
        {
            var row = Row(UserKey);
            row["odata.etag"] = "W/\"fictional-existing-user\"";
            row["Disabled"] = disabled;
            row["Created@odata.type"] = "Edm.DateTime"; row["Created"] = Created.AddDays(-1);
            return Success(row);
        });
        internal void ExpectUnavailableUser() => Repository.ExpectRead(nameof(User), UserKey,
            () => Failure(HttpStatusCode.ServiceUnavailable, "ServerBusy"));
        internal void ExpectMissingUser() => Repository.ExpectRead(nameof(User), UserKey,
            () => Failure(HttpStatusCode.NotFound, "EntityNotFound"));
        internal void ExpectRetained(bool changed = false) => Repository.ExpectRead(nameof(Login), SelectedKey, () =>
        {
            var row = OrdinaryLogin(true);
            if (changed) row["Created"] = Created.AddDays(1);
            return Success(row);
        });

        internal void ExpectThroughConsumedReadback()
        {
            ExpectOriginal();
            ExpectMerge();
            ExpectConsumed(); // signed partial facet acknowledgement
            ExpectConsumed(); // exact owning consumed observation
        }

        internal void ExpectPositiveStore()
        {
            ExpectThroughConsumedReadback();
            ExpectActiveUser();
            ExpectRetained();
        }

        internal void SupplyActiveCheck(AppLoginCheckOutcome outcome = AppLoginCheckOutcome.Confirmed)
        {
            Checks.Setup(x => x.ObserveActiveUserAsync(Application, FictionalUser, Token)).Returns(() =>
            {
                // The separate existing-context check is supplied only after
                // all exact signed store observations and one conditional write.
                Repository.AssertCalls(6);
                Observations.Add("active");
                return Task.FromResult(new AppLoginSubjectObservation(Application, FictionalUser, outcome));
            });
        }

        internal void SupplyPolicy(AppLoginPolicyOutcome outcome = AppLoginPolicyOutcome.PrimaryPermitted)
        {
            Checks.Setup(x => x.ObserveCurrentPolicyAsync(Application, FictionalUser, Token)).Returns(() =>
            {
                Observations.Add("policy");
                return Task.FromResult(new AppLoginPolicyObservation(Application, FictionalUser, outcome,
                    AppLoginEnrollmentEvidence.UnsupportedOrNotEnrolled));
            });
        }

        internal void SupplyAudit(AppLoginAuditOutcome outcome = AppLoginAuditOutcome.RequiredWriteConfirmed, bool expire = false)
        {
            Checks.Setup(x => x.CompleteExistingAuditAsync(Application, FictionalUser, Token)).Returns(() =>
            {
                Observations.Add("audit");
                // A fake disposition only, never an audit write.
                if (expire) Clock.Now = Start.AddMinutes(7); // original issuance+10
                return Task.FromResult(new AppLoginAuditObservation(Application, FictionalUser, outcome));
            });
        }

        internal async Task<AppLoginCandidateResult> Evaluate()
        {
            using JsonDocument body = JsonDocument.Parse(JsonSerializer.Serialize(new
            {
                logins = new[] { new { loginKind = "email", identity = ExistingDeliveryComposition.Mailbox, credential = InventedInput } },
            }));
            return await coordinator.EvaluateInteractiveAsync(Application, body.RootElement, Token);
        }

        internal static void AssertCandidate(AppLoginCandidateResult result, AppLoginCandidateOutcome outcome)
        {
            Assert.AreEqual(outcome, result.Outcome);
            if (outcome == AppLoginCandidateOutcome.InteractiveCandidate)
            {
                Assert.AreEqual(Application, result.Application);
                Assert.AreEqual(FictionalUser, result.User);
                Assert.AreEqual(nameof(AppLoginCandidateResult), result.ToString());
            }
            else
            {
                Assert.IsNull(result.Application);
                Assert.IsNull(result.User);
            }
        }

        internal void CheckCalls(int sdkCalls, int reads, int userReads, params string[] checks)
        {
            Repository.AssertCalls(sdkCalls);
            Store.Verify(x => x.ReadLoginAsync(SelectedKey, Token), Times.Exactly(reads));
            Store.Verify(x => x.WriteCredentialAsync(SelectedKey, Before, Consumed, 0, Token), Times.Once);
            Store.Verify(x => x.ReadUserAsync(FictionalUser, Token), Times.Exactly(userReads));
            Store.VerifyNoOtherCalls(); // no create, reserve, link or alternative key
            Proof.Verify(x => x.ObserveExistingScope(Application), Times.Once);
            Proof.Verify(x => x.Check(SelectedKey, PriorOperation, InventedInput, InventedVerifier), Times.Once);
            Proof.VerifyNoOtherCalls(); // no generation, delivery permit or other checks
            Checks.Verify(x => x.ObserveAppAsync(Application, Token), Times.Once);
            Checks.Verify(x => x.ObserveActiveUserAsync(Application, FictionalUser, Token), Times.Exactly(checks.Count(s => s == "active")));
            Checks.Verify(x => x.ObserveCurrentPolicyAsync(Application, FictionalUser, Token), Times.Exactly(checks.Count(s => s == "policy")));
            Checks.Verify(x => x.CompleteExistingAuditAsync(Application, FictionalUser, Token), Times.Exactly(checks.Count(s => s == "audit")));
            Checks.VerifyNoOtherCalls();
            CollectionAssert.AreEqual(checks, Observations.ToArray());
            Channel.VerifyNoOtherCalls(); // never enqueue or request delivery
        }

        public void Dispose()
        {
            Cancellation.Dispose();
            Repository.Dispose();
        }
    }

    [TestMethod]
    public async Task ReturningCandidateCompositionRequiresExactStoreWinnerAndEverySuppliedExistingCheck()
    {
        using ReturningCandidateComposition fixture = new();
        fixture.ExpectPositiveStore();
        fixture.SupplyActiveCheck();
        fixture.SupplyPolicy();
        fixture.SupplyAudit();
        ReturningCandidateComposition.AssertCandidate(await fixture.Evaluate(), AppLoginCandidateOutcome.InteractiveCandidate);
        fixture.CheckCalls(6, 3, 1, "app", "active", "policy", "audit");
    }

    [TestMethod]
    public async Task ReturningCandidateCompositionStaleOrUncertainConditionalNeverReadsUserOrLaterChecks()
    {
        foreach (var (status, error, outcome) in new[]
        {
            (HttpStatusCode.PreconditionFailed, "UpdateConditionNotSatisfied", AppLoginCandidateOutcome.Rejected),
            (HttpStatusCode.ServiceUnavailable, "ServerBusy", AppLoginCandidateOutcome.Unavailable),
        })
        {
            using ReturningCandidateComposition fixture = new();
            fixture.ExpectOriginal();
            fixture.ExpectMerge(status, error);
            ReturningCandidateComposition.AssertCandidate(await fixture.Evaluate(), outcome);
            fixture.CheckCalls(2, 1, 0, "app");
        }
    }

    [TestMethod]
    public async Task ReturningCandidateCompositionNeverReplacesMissingDisabledOrUncertainLinkedUser()
    {
        foreach (int outcome in new[] { 0, 1, 2 })
        {
            using ReturningCandidateComposition fixture = new();
            fixture.ExpectThroughConsumedReadback();
            switch (outcome)
            {
                case 0: fixture.ExpectMissingUser(); break;
                case 1: fixture.ExpectActiveUser(disabled: true); break;
                case 2: fixture.ExpectUnavailableUser(); break;
            }
            ReturningCandidateComposition.AssertCandidate(await fixture.Evaluate(),
                outcome == 2 ? AppLoginCandidateOutcome.Unavailable : AppLoginCandidateOutcome.Rejected);
            fixture.CheckCalls(5, 2, 1, "app");
        }
        using ReturningCandidateComposition changed = new();
        changed.ExpectThroughConsumedReadback();
        changed.ExpectActiveUser();
        changed.ExpectRetained(changed: true);
        ReturningCandidateComposition.AssertCandidate(await changed.Evaluate(), AppLoginCandidateOutcome.Unavailable);
        changed.CheckCalls(6, 3, 1, "app");
    }

    [TestMethod]
    public async Task ReturningCandidateCompositionCannotReturnCandidateFromUnqualifiedCurrentChecksOrExpiredAudit()
    {
        using (ReturningCandidateComposition inactive = new())
        {
            inactive.ExpectPositiveStore();
            inactive.SupplyActiveCheck(AppLoginCheckOutcome.Rejected);
            ReturningCandidateComposition.AssertCandidate(await inactive.Evaluate(), AppLoginCandidateOutcome.Rejected);
            inactive.CheckCalls(6, 3, 1, "app", "active");
        }
        using (ReturningCandidateComposition denied = new())
        {
            denied.ExpectPositiveStore();
            denied.SupplyActiveCheck();
            denied.SupplyPolicy(AppLoginPolicyOutcome.Denied);
            ReturningCandidateComposition.AssertCandidate(await denied.Evaluate(), AppLoginCandidateOutcome.Rejected);
            denied.CheckCalls(6, 3, 1, "app", "active", "policy");
        }
        foreach (bool expire in new[] { false, true })
        {
            using ReturningCandidateComposition fixture = new();
            fixture.ExpectPositiveStore();
            fixture.SupplyActiveCheck();
            fixture.SupplyPolicy();
            fixture.SupplyAudit(expire ? AppLoginAuditOutcome.RequiredWriteConfirmed : AppLoginAuditOutcome.Unknown, expire);
            ReturningCandidateComposition.AssertCandidate(await fixture.Evaluate(),
                expire ? AppLoginCandidateOutcome.Rejected : AppLoginCandidateOutcome.Unavailable);
            fixture.CheckCalls(6, 3, 1, "app", "active", "policy", "audit");
        }
    }

    private static Dictionary<string, object> Row(DeliveredLoginKey key) => new()
    {
        ["odata.etag"] = Before, ["PartitionKey"] = key.Partition, ["RowKey"] = key.Row,
    };

    private static HttpResponseMessage Success(Dictionary<string, object> row, string? header = null)
    {
        HttpResponseMessage response = new(HttpStatusCode.OK) { Content = Json(row) };
        response.Headers.TryAddWithoutValidation("ETag", header ?? (string)row["odata.etag"]);
        return response;
    }

    private static StringContent Json(object body) =>
        new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");

    private static HttpResponseMessage Failure(HttpStatusCode status, string code)
    {
        HttpResponseMessage response = new(status)
        {
            Content = Json(new Dictionary<string, object> { ["odata.error"] = new { code, message = new { lang = "en", value = "fictional" } } }),
        };
        response.Headers.TryAddWithoutValidation("x-ms-error-code", code);
        return response;
    }

    private sealed class Fixture : IDisposable
    {
        internal bool Mode { get; set; } = true;
        internal bool Single { get; set; } = true;
        internal Mock<IAzureTableClientFactory> Factory { get; } = new(MockBehavior.Strict);
        internal ResponseHandler Handler { get; } = new();
        internal DeliveredLoginRepositoryOutcomeAdapter Adapter { get; }

        private readonly DeliveredLoginKey loginKey;

        internal Fixture(DeliveredLoginKey? selectedLoginKey = null)
        {
            loginKey = selectedLoginKey ?? Key;
            TableClientOptions options = new() { Transport = new HttpClientTransport(Handler) };
            options.Retry.MaxRetries = 0;
            // This inert literal is not a signed or usable credential. The SDK
            // requires a nonempty SAS argument even with an in-memory handler.
            // The handler is non-forwarding; no actual service or network.
            TableServiceClient storage = new(new Uri("https://fixture.invalid"), new AzureSasCredential("sig=fictional"), options);
            Factory.SetupGet(f => f.ReportSemanticFailures).Returns(() => Mode);
            Factory.SetupGet(f => f.GuaranteesSingleAttemptWrites).Returns(() => Single);
            Factory.Setup(f => f.CreateClientAsync(It.Is<IEnumerable<DatabasePermissions>>(p => p.SequenceEqual(new[] { DatabasePermissions.Query })),
                nameof(Login), loginKey.Partition, It.IsAny<CancellationToken>())).ReturnsAsync(storage);
            Factory.Setup(f => f.CreateClientAsync(It.Is<IEnumerable<DatabasePermissions>>(p => p.SequenceEqual(new[] { DatabasePermissions.Query })),
                nameof(User), User.BuildPartitionKey(FictionalUser), It.IsAny<CancellationToken>())).ReturnsAsync(storage);
            Factory.Setup(f => f.CreateClientAsync(It.Is<IEnumerable<DatabasePermissions>>(p => p.SequenceEqual(new[] { DatabasePermissions.Update })),
                nameof(Login), null, It.IsAny<CancellationToken>())).ReturnsAsync(storage);
            Factory.Setup(f => f.CreateClientAsync(It.Is<IEnumerable<DatabasePermissions>>(p => p.SequenceEqual(new[] { DatabasePermissions.Add })),
                nameof(Login), null, It.IsAny<CancellationToken>())).ReturnsAsync(storage);
            Factory.Setup(f => f.CreateClientAsync(It.Is<IEnumerable<DatabasePermissions>>(p => p.SequenceEqual(new[] { DatabasePermissions.Add })),
                nameof(User), null, It.IsAny<CancellationToken>())).ReturnsAsync(storage);
            Adapter = new(Factory.Object);
        }

        internal void ExpectRead(string table, DeliveredLoginKey key, Func<HttpResponseMessage> response) =>
            Handler.Expect(async (request, token) =>
            {
                Assert.AreEqual(HttpMethod.Get, request.Method);
                AssertKey(request, table, key);
                Assert.IsNull(request.Headers.Authorization);
                Assert.IsNull(request.Content);
                await Task.CompletedTask;
                return response();
            });

        internal void ExpectWrite(HttpStatusCode status, string? version = null, string? error = null, Action? during = null,
            string expectedOpaque = Opaque, int expectedAttempts = 2) =>
            Handler.Expect(async (request, token) =>
            {
                Assert.AreEqual("PATCH", request.Method.Method);
                AssertKey(request, nameof(Login), loginKey);
                Assert.IsNull(request.Headers.Authorization);
                Assert.AreEqual(Before, request.Headers.GetValues("If-Match").Single());
                Assert.IsNotNull(request.Content);
                using JsonDocument body = JsonDocument.Parse(await request.Content.ReadAsStringAsync(token));
                CollectionAssert.AreEquivalent(SparseFields,
                    body.RootElement.EnumerateObject().Select(p => p.Name).ToArray());
                Assert.AreEqual(loginKey.Partition, body.RootElement.GetProperty("PartitionKey").GetString());
                Assert.AreEqual(loginKey.Row, body.RootElement.GetProperty("RowKey").GetString());
                Assert.AreEqual(expectedOpaque, body.RootElement.GetProperty("Credentials").GetString());
                Assert.AreEqual(expectedAttempts, body.RootElement.GetProperty("AttemptsLeft").GetInt32());
                during?.Invoke();
                if (error is not null) return Failure(status, error);
                HttpResponseMessage response = new(status);
                if (version is not null) response.Headers.TryAddWithoutValidation("ETag", version);
                return response;
            });

        internal void ExpectCreate(string opaque, int attempts, DateTimeOffset created, HttpStatusCode status,
            string? error, bool lostResponse, Action? during) =>
            Handler.Expect(async (request, token) =>
            {
                Assert.AreEqual(HttpMethod.Post, request.Method);
                Assert.IsNotNull(request.RequestUri);
                Assert.AreEqual("fixture.invalid", request.RequestUri.Host);
                Assert.AreEqual("/" + nameof(Login), request.RequestUri.AbsolutePath);
                Assert.IsNull(request.Headers.Authorization);
                Assert.IsFalse(request.Headers.Contains("If-Match"));
                Assert.IsNotNull(request.Content);
                using JsonDocument document = JsonDocument.Parse(await request.Content.ReadAsStringAsync(token));
                var body = document.RootElement;
                CollectionAssert.AreEquivalent(new[] { "PartitionKey", "RowKey", "User@odata.type", "User",
                    "Created@odata.type", "Created", "Credentials", "AttemptsLeft" },
                    body.EnumerateObject().Select(p => p.Name).ToArray());
                Assert.AreEqual(loginKey.Partition, body.GetProperty("PartitionKey").GetString());
                Assert.AreEqual(loginKey.Row, body.GetProperty("RowKey").GetString());
                Assert.AreEqual("Edm.Guid", body.GetProperty("User@odata.type").GetString());
                Assert.AreEqual(Guid.Empty, body.GetProperty("User").GetGuid());
                Assert.AreEqual("Edm.DateTime", body.GetProperty("Created@odata.type").GetString());
                Assert.IsTrue(body.GetProperty("Created").GetDateTimeOffset().EqualsExact(created));
                Assert.AreEqual(opaque, body.GetProperty("Credentials").GetString());
                Assert.AreEqual(attempts, body.GetProperty("AttemptsLeft").GetInt32());
                during?.Invoke();
                if (lostResponse) throw new HttpRequestException("Invented missing ordinary delivery create response.");
                if (error is not null) return Failure(status, error);
                HttpResponseMessage response = new(status);
                response.Headers.TryAddWithoutValidation("ETag", After);
                return response;
            });

        internal void ExpectUserCreate(DeliveredLoginKey key, DateTimeOffset created, HttpStatusCode status,
            string? error, bool lostResponse, Action? during, Guid? marker = null) =>
            Handler.Expect(async (request, token) =>
            {
                Assert.AreEqual(HttpMethod.Post, request.Method);
                Assert.IsNotNull(request.RequestUri);
                Assert.AreEqual("fixture.invalid", request.RequestUri.Host);
                Assert.AreEqual("/" + nameof(User), request.RequestUri.AbsolutePath);
                Assert.IsNull(request.Headers.Authorization);
                Assert.IsFalse(request.Headers.Contains("If-Match"));
                Assert.IsNotNull(request.Content);
                using JsonDocument document = JsonDocument.Parse(await request.Content.ReadAsStringAsync(token));
                var body = document.RootElement;
                string[] expectedFields = marker is null
                    ? ["PartitionKey", "RowKey", "Disabled", "Created@odata.type", "Created"]
                    : ["PartitionKey", "RowKey", "Disabled", "Created@odata.type", "Created", "RegistrationID@odata.type", "RegistrationID"];
                CollectionAssert.AreEquivalent(expectedFields, body.EnumerateObject().Select(p => p.Name).ToArray());
                if (marker is Guid registration)
                {
                    Assert.AreEqual("Edm.Guid", body.GetProperty("RegistrationID@odata.type").GetString());
                    Assert.AreEqual(registration, body.GetProperty("RegistrationID").GetGuid());
                }
                Assert.AreEqual(key.Partition, body.GetProperty("PartitionKey").GetString());
                Assert.AreEqual(key.Row, body.GetProperty("RowKey").GetString());
                Assert.IsFalse(body.GetProperty("Disabled").GetBoolean());
                Assert.AreEqual("Edm.DateTime", body.GetProperty("Created@odata.type").GetString());
                Assert.IsTrue(body.GetProperty("Created").GetDateTimeOffset().EqualsExact(created));
                during?.Invoke();
                if (lostResponse) throw new HttpRequestException("Invented missing ordinary candidate create response.");
                if (error is not null) return Failure(status, error);
                HttpResponseMessage response = new(status);
                response.Headers.TryAddWithoutValidation("ETag", After);
                return response;
            });

        internal void ExpectLink(Guid user, HttpStatusCode status, string? error, bool lostResponse, Action? during,
            string expectedBefore = Before, string returnedVersion = After) =>
            Handler.Expect(async (request, token) =>
            {
                Assert.AreEqual("PATCH", request.Method.Method);
                AssertKey(request, nameof(Login), loginKey);
                Assert.IsNull(request.Headers.Authorization);
                Assert.AreEqual(expectedBefore, request.Headers.GetValues("If-Match").Single());
                Assert.IsNotNull(request.Content);
                using JsonDocument document = JsonDocument.Parse(await request.Content.ReadAsStringAsync(token));
                var body = document.RootElement;
                CollectionAssert.AreEquivalent(new[] { "PartitionKey", "RowKey", "User@odata.type", "User" },
                    body.EnumerateObject().Select(p => p.Name).ToArray());
                Assert.AreEqual(loginKey.Partition, body.GetProperty("PartitionKey").GetString());
                Assert.AreEqual(loginKey.Row, body.GetProperty("RowKey").GetString());
                Assert.AreEqual("Edm.Guid", body.GetProperty("User@odata.type").GetString());
                Assert.AreEqual(user, body.GetProperty("User").GetGuid());
                during?.Invoke();
                if (lostResponse) throw new HttpRequestException("Invented missing ordinary link response.");
                if (error is not null) return Failure(status, error);
                HttpResponseMessage response = new(status);
                response.Headers.TryAddWithoutValidation("ETag", returnedVersion);
                return response;
            });

        internal void ExpectLegacyCompletion(string expectedBefore, string returnedVersion,
            HttpStatusCode status = HttpStatusCode.NoContent, string? error = null, bool lostResponse = false) =>
            Handler.Expect(async (request, token) =>
            {
                Assert.AreEqual("PATCH", request.Method.Method);
                AssertKey(request, nameof(Login), loginKey);
                Assert.IsNull(request.Headers.Authorization);
                Assert.AreEqual(expectedBefore, request.Headers.GetValues("If-Match").Single());
                Assert.IsNotNull(request.Content);
                using JsonDocument document = JsonDocument.Parse(await request.Content.ReadAsStringAsync(token));
                var body = document.RootElement;
                CollectionAssert.AreEquivalent(new[] { "PartitionKey", "RowKey", "RegistrationPending" },
                    body.EnumerateObject().Select(p => p.Name).ToArray());
                Assert.AreEqual(loginKey.Partition, body.GetProperty("PartitionKey").GetString());
                Assert.AreEqual(loginKey.Row, body.GetProperty("RowKey").GetString());
                Assert.IsFalse(body.GetProperty("RegistrationPending").GetBoolean());
                if (lostResponse) throw new HttpRequestException("Invented missing legacy completion response.");
                if (error is not null) return Failure(status, error);
                HttpResponseMessage response = new(status);
                response.Headers.TryAddWithoutValidation("ETag", returnedVersion);
                return response;
            });

        private static void AssertKey(HttpRequestMessage request, string table, DeliveredLoginKey key)
        {
            Assert.IsNotNull(request.RequestUri);
            Assert.AreEqual("fixture.invalid", request.RequestUri.Host);
            string path = Uri.UnescapeDataString(request.RequestUri.AbsolutePath);
            Assert.AreEqual($"/{table}(PartitionKey='{key.Partition}',RowKey='{key.Row}')", path);
        }

        internal void AssertCalls(int expected, int lostResponses = 0)
        {
            Assert.AreEqual(expected, Handler.Calls);
            Assert.AreEqual(expected - lostResponses, Handler.ValidatedCalls);
            Assert.IsFalse(Handler.Pending);
            Factory.Verify(f => f.CreateClientAsync(It.IsAny<IEnumerable<DatabasePermissions>>(),
                It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Exactly(expected));
        }

        public void Dispose() => Handler.Dispose();
    }

    private sealed class ResponseHandler : HttpMessageHandler
    {
        private readonly Queue<Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>> expected = new();
        internal int Calls { get; private set; }
        internal int ValidatedCalls { get; private set; }
        internal bool Pending => expected.Count != 0;
        internal void Expect(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> response) =>
            expected.Enqueue(response);
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Calls++;
            Assert.IsTrue(expected.TryDequeue(out var receipt), "Unexpected fictional SDK operation.");
            Assert.IsNotNull(receipt);
            HttpResponseMessage response = await receipt(request, token);
            ValidatedCalls++;
            return response;
        }
    }
}
