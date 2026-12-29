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

    // Already-linked ordinary row only. All proof/check dispositions are
    // predetermined invented observations; there is no verifier, issuer,
    // real account, actual audit, delivery, registration or provider.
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

        private static void AssertKey(HttpRequestMessage request, string table, DeliveredLoginKey key)
        {
            Assert.IsNotNull(request.RequestUri);
            Assert.AreEqual("fixture.invalid", request.RequestUri.Host);
            string path = Uri.UnescapeDataString(request.RequestUri.AbsolutePath);
            Assert.AreEqual($"/{table}(PartitionKey='{key.Partition}',RowKey='{key.Row}')", path);
        }

        internal void AssertCalls(int expected)
        {
            Assert.AreEqual(expected, Handler.Calls);
            Assert.AreEqual(expected, Handler.ValidatedCalls);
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
