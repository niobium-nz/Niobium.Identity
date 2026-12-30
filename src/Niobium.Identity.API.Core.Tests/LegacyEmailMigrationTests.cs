using System.Security.Cryptography;
using Azure.Data.Tables;
using Microsoft.Extensions.Logging.Abstractions;
using Niobium.Database.StorageTable;
using Tables = Niobium.Identity.API.Core.Tests.SemanticDeliveredRepositoryCompatibilityTests;

namespace Niobium.Identity.API.Core.Tests;

public sealed partial class TOTPLoginLifecycleTests
{
    private static TableEntity HistoricalEmail() => new(Key(App).Partition, Original)
    {
        ["User"] = Candidate, ["RegistrationPending"] = true, ["RegistrationID"] = Marker,
        ["WindowStart"] = Start.AddMinutes(-2), ["SentAt"] = Start, ["Sends"] = 2,
        ["AttemptsLeft"] = 5, ["EmailChallengeConsumed"] = false, ["Challenge"] = Guid.NewGuid(),
        ["Created"] = Start.AddDays(-1), ["Unrelated"] = "preserved",
    };

    [TestMethod]
    public Task LegacyEmailTypedWriterRequiresExpiryAndPreservesTheBudgetUntilFreshVerification() =>
        Tables.WithTablesAsync(async tables =>
        {
            BoundLogin login = new(tables);
            LegacyEmailMigration migration = new(new(tables.Factory.Object), login.Clock);
            var key = Key(App, Original);
            var old = new Login
            {
                PartitionKey = key.Partition, RowKey = key.Row, RegistrationPending = true, RegistrationID = Marker,
            };
            Assert.IsNotNull(old.Issue(RandomNumberGenerator.GetBytes(32), Start, inspectInTest: false));
            var legacyRepository = new CloudTableRepository<Login>(tables.Factory.Object,
                NullLogger<CloudTableRepository<Login>>.Instance) { TableName = nameof(Login) };
            await legacyRepository.CreateAsync(old, replaceIfExist: false);
            var stored = await login.ReadLogin(Original);
            Assert.IsFalse(stored.ContainsKey("Credentials"));
            login.Clock.Now = Start.AddMinutes(10).AddTicks(-1);
            var first = await migration.InspectAsync(key, default);
            Assert.IsFalse(first.Eligible);
            Assert.AreEqual(LegacyRegistrationEvidenceShape.PendingWithoutReservationShape, first.Shape);
            Assert.AreEqual(stored.ETag.ToString(), first.Version);
            Assert.AreEqual(LoginLifecycleWriteOutcome.Unknown, await migration.PrepareAsync(key, first, default));
            Assert.AreEqual(stored.ETag, (await login.ReadLogin(Original)).ETag);

            login.Clock.Now = Start.AddMinutes(10);
            Assert.AreEqual(LoginLifecycleWriteOutcome.Unknown, await migration.PrepareAsync(key, first, default));
            var reviewed = await migration.InspectAsync(key, default);
            Assert.IsTrue(reviewed.Eligible);
            Assert.AreEqual(LoginLifecycleWriteOutcome.Confirmed,
                await migration.PrepareAsync(key, reviewed, default));
            var changed = await login.ReadLogin(Original);
            Assert.AreEqual(0, changed.GetInt32("AttemptsLeft"));
            Assert.AreEqual(DeliveredCredentialReadShape.KnownNoUsableVerifier,
                DeliveredCredentialRepresentation.Read(changed.GetString("Credentials"), out var inactive));
            Assert.IsNotNull(inactive);
            Assert.IsTrue(inactive.OperationId == old.Challenge.ToString("N"));
            Assert.AreEqual(Start, inactive.SendWindowStart);
            Assert.AreEqual(Start, inactive.OriginalIssuedAt);
            Assert.AreEqual(Start.AddMinutes(1), inactive.ResendNotBefore);
            Assert.AreEqual(1, inactive.SendCount);
            Assert.AreEqual(LoginLifecycleStatus.Denied, (await login.Verify(Original)).Status);
            Assert.AreEqual(0, login.Policy.CheckCalls);
            Assert.IsEmpty(await login.Users());
            Assert.IsEmpty(login.Channel.Windows);
            Assert.AreEqual(LoginLifecycleStatus.DeliveryAccepted, (await login.Request(Original)).Status);
            var fresh = await login.ReadLogin(Original);
            Assert.AreEqual(DeliveredCredentialReadShape.KnownOpaqueVerifier,
                DeliveredCredentialRepresentation.Read(fresh.GetString("Credentials"), out var current));
            Assert.AreEqual(2, current!.SendCount);
            Assert.AreEqual(Start, current.SendWindowStart);
            Assert.IsFalse((await migration.InspectAsync(key, default)).Eligible);
            Assert.AreEqual(LoginLifecycleWriteOutcome.Unknown, await migration.PrepareAsync(key, await migration.InspectAsync(key, default), default));
            Assert.AreEqual(fresh.ETag, (await login.ReadLogin(Original)).ETag);
            Assert.AreEqual(LoginLifecycleStatus.VerifiedUserCandidate, (await login.Verify(Original)).Status);
            Assert.HasCount(1, await login.Users());
            Assert.HasCount(1, login.Channel.Windows);
        });

    [TestMethod]
    [DataRow("pre-marker", LegacyRegistrationEvidenceShape.PreMarkerLinkMatchingUserShape)]
    [DataRow("linked", LegacyRegistrationEvidenceShape.NonPendingLinkMatchingUserShape)]
    [DataRow("reserved", LegacyRegistrationEvidenceShape.PendingReservationUserAbsentShape)]
    [DataRow("inserted", LegacyRegistrationEvidenceShape.PendingReservationMarkerMatchedUserShape)]
    public Task LegacyEmailPreparationRetainsTheExactAccountAndPendingState(string kind, object shape) =>
        Tables.WithTablesAsync(async tables =>
        {
            BoundLogin login = new(tables);
            login.Clock.Now = Start.AddMinutes(10);
            LegacyEmailMigration migration = new(new(tables.Factory.Object), login.Clock);
            var key = Key(App, Original);
            var row = HistoricalEmail();
            if (kind == "pre-marker") { row.Remove("RegistrationPending"); row.Remove("RegistrationID"); }
            if (kind == "linked") row["RegistrationPending"] = false;
            row["Sends"] = 5;
            if (kind == "reserved")
            {
                row["AttemptsLeft"] = 0;
                row["EmailChallengeConsumed"] = true;
            }
            if (kind != "reserved")
                await tables.RawUser.AddEntityAsync(new TableEntity(User.BuildPartitionKey(Candidate), User.BuildRowKey(Candidate))
                    { ["RegistrationID"] = Marker, ["Disabled"] = false });
            await tables.RawLogin.AddEntityAsync(row);
            var before = await login.ReadLogin(Original);
            var review = await migration.InspectAsync(key, default);
            Assert.AreEqual((LegacyRegistrationEvidenceShape)shape, review.Shape);
            Assert.IsTrue(review.Eligible);
            Assert.AreEqual(LoginLifecycleWriteOutcome.Confirmed, await migration.PrepareAsync(key, review, default));
            var after = await login.ReadLogin(Original);
            foreach (string field in new[] { "Created", "RegistrationPending", "RegistrationID", "User", "Unrelated" })
            {
                Assert.AreEqual(before.TryGetValue(field, out var prior), after.TryGetValue(field, out var next));
                Assert.AreEqual(prior, next);
            }
            Assert.AreEqual(LoginLifecycleStatus.Limited, (await login.Request(Original)).Status);
            Assert.IsEmpty(login.Channel.Windows);
            login.Clock.Now = Start.AddMinutes(58);
            Assert.AreEqual(LoginLifecycleStatus.DeliveryAccepted, (await login.Request(Original)).Status);
            Assert.AreEqual(Candidate, (await login.Verify(Original)).User);
            Assert.HasCount(1, await login.Users());
        });

    [TestMethod]
    public Task LegacyEmailUnresolvedRowsAndUnrelatedCredentialsRemainUntouched() =>
        Tables.WithTablesAsync(async tables =>
        {
            BoundLogin login = new(tables);
            login.Clock.Now = Start.AddDays(1);
            LegacyEmailMigration migration = new(new(tables.Factory.Object), login.Clock);
            int index = 0;
            foreach (Action<TableEntity> alter in new Action<TableEntity>[]
            {
                row => row["RegistrationPending"] = false, // committed User missing
                row => row.Remove("User"),
                row => row.Remove("RegistrationID"),
                row => row.Remove("SentAt"),
                row => row["Sends"] = 0,
                row => row["Sends"] = 1, // first send must start its window
                row => { row["User"] = Guid.Empty; row["AttemptsLeft"] = 0; row["EmailChallengeConsumed"] = true; },
                row => row["WindowStart"] = Start.AddHours(-1),
                row => row["EmailChallengeConsumed"] = true,
                row => row["AttemptsLeft"] = 6,
                row => row["Challenge"] = Guid.Empty,
                row => row["challenge"] = Guid.NewGuid(),
                row => row["Credentials"] = 3,
                row => row["credentials"] = "unrelated",
                row => row["Credentials"] = "unrecognized",
                row => row["Credentials"] = "",
                row => row.PartitionKey = Login.BuildPartitionKey(AuthenticationKind.Username, App.ToKey()),
            })
            {
                var row = HistoricalEmail();
                row.RowKey = $"historical-{index++}@example.invalid";
                alter(row);
                await tables.RawLogin.AddEntityAsync(row);
                var key = new DeliveredLoginKey(row.PartitionKey, row.RowKey);
                async Task<TableEntity> Read() => (await tables.RawLogin.GetEntityAsync<TableEntity>(key.Partition, key.Row)).Value;
                var before = await Read();
                Assert.IsFalse((await migration.InspectAsync(key, default)).Eligible);
                Assert.AreEqual(LoginLifecycleWriteOutcome.Unknown, await migration.PrepareAsync(key, await migration.InspectAsync(key, default), default));
                Assert.AreEqual(before.ETag, (await Read()).ETag);
            }
            Assert.IsEmpty(await login.Users());
            Assert.IsEmpty(login.Channel.Windows);
        });

    [TestMethod]
    [DataRow("disabled")]
    [DataRow("missing-state")]
    [DataRow("pending-marker-difference")]
    [DataRow("completed-marker-difference")]
    public Task LegacyEmailPreparationHoldsDisabledIncompleteOrMismatchedAccountEvidence(string kind) =>
        Tables.WithTablesAsync(async tables =>
        {
            BoundLogin login = new(tables);
            login.Clock.Now = Start.AddDays(1);
            LegacyEmailMigration migration = new(new(tables.Factory.Object), login.Clock);
            var key = Key(App, Original);
            var row = HistoricalEmail();
            if (kind == "completed-marker-difference") row["RegistrationPending"] = false;
            await tables.RawLogin.AddEntityAsync(row);
            var user = new TableEntity(User.BuildPartitionKey(Candidate), User.BuildRowKey(Candidate))
            {
                ["RegistrationID"] = kind.EndsWith("-difference", StringComparison.Ordinal) ? Guid.NewGuid() : Marker,
            };
            if (kind != "missing-state") user["Disabled"] = kind == "disabled";
            await tables.RawUser.AddEntityAsync(user);
            var original = await login.ReadLogin(Original);
            var account = (await login.Users()).Single();
            var review = await migration.InspectAsync(key, default);
            Assert.IsFalse(review.Eligible);
            Assert.AreEqual(LoginLifecycleWriteOutcome.Unknown, await migration.PrepareAsync(key, review, default));
            Assert.AreEqual(original.ETag, (await login.ReadLogin(Original)).ETag);
            Assert.AreEqual(account.ETag, (await login.Users()).Single().ETag);
            Assert.IsEmpty(login.Channel.Windows);
        });

    [TestMethod]
    public Task LegacyEmailMigrationBindsTheReviewedKeyRepositoryAndAccountEvidence() =>
        Tables.WithTablesAsync(async tables =>
        {
            BoundLogin login = new(tables);
            login.Clock.Now = Start.AddHours(1);
            LegacyEmailMigration migration = new(new(tables.Factory.Object), login.Clock);
            var key = Key(App, Original);
            await tables.RawLogin.AddEntityAsync(HistoricalEmail());
            var other = HistoricalEmail();
            other.RowKey = Mailbox;
            await tables.RawLogin.AddEntityAsync(other);
            var exact = await migration.InspectAsync(key, default);
            var normalized = await migration.InspectAsync(Key(App), default);
            Assert.IsTrue(exact.Eligible && normalized.Eligible);
            // Model two different keys sharing one provider version.
            Assert.AreEqual(LoginLifecycleWriteOutcome.Unknown,
                await migration.PrepareAsync(key, normalized with { Version = exact.Version }, default));
            LegacyEmailMigration otherScope = new(new(tables.Factory.Object), login.Clock);
            Assert.AreEqual(LoginLifecycleWriteOutcome.Unknown, await otherScope.PrepareAsync(key, exact, default));
            await tables.RawUser.AddEntityAsync(new TableEntity(User.BuildPartitionKey(Candidate), User.BuildRowKey(Candidate))
                { ["RegistrationID"] = Marker, ["Disabled"] = false });
            Assert.IsTrue((await migration.InspectAsync(key, default)).Eligible);
            Assert.AreEqual(LoginLifecycleWriteOutcome.Unknown, await migration.PrepareAsync(key, exact, default));
            Assert.AreEqual(exact.Version, (await login.ReadLogin(Original)).ETag.ToString());
            Assert.AreEqual(normalized.Version, (await login.ReadLogin()).ETag.ToString());
        });

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public Task LegacyEmailMigrationNeverRepeatsAnUncertainMergeOrOverwritesAReplacement(bool loseReceipt)
    {
        WriteInterruption interruption = new();
        return Tables.WithTablesAsync(async tables =>
        {
            BoundLogin login = new(tables);
            login.Clock.Now = Start.AddHours(1);
            LegacyEmailMigration migration = new(new(tables.Factory.Object), login.Clock);
            var key = Key(App, Original);
            await tables.RawLogin.AddEntityAsync(HistoricalEmail());
            var review = await migration.InspectAsync(key, default);
            Assert.IsTrue(review.Eligible);
            await Assert.ThrowsAsync<OperationCanceledException>(() =>
                migration.PrepareAsync(key, review, new CancellationToken(true)));
            Assert.AreEqual(LoginLifecycleWriteOutcome.Unknown, await migration.PrepareAsync(key, review with { Version = "*" }, default));
            interruption.Arm(1, loseReceipt, async () =>
            {
                if (loseReceipt) throw new IOException("Simulated lost acknowledgement.");
                var replacement = await login.ReadLogin(Original);
                replacement["Challenge"] = Guid.NewGuid();
                replacement["Sends"] = 3;
                await tables.RawLogin.UpdateEntityAsync(replacement, replacement.ETag);
            });
            Assert.AreEqual(loseReceipt ? LoginLifecycleWriteOutcome.Unknown : LoginLifecycleWriteOutcome.Rejected,
                await migration.PrepareAsync(key, review, default));
            var after = await login.ReadLogin(Original);
            Assert.AreEqual(loseReceipt, after.ContainsKey("Credentials"));
            Assert.AreEqual(loseReceipt ? 2 : 3, after.GetInt32("Sends"));
            Assert.AreEqual(LoginLifecycleWriteOutcome.Unknown, await migration.PrepareAsync(key, review, default));
            Assert.AreEqual(after.ETag, (await login.ReadLogin(Original)).ETag);
            Assert.IsEmpty(login.Channel.Windows);
            Assert.IsEmpty(await login.Users());
        }, interruption);
    }
}
