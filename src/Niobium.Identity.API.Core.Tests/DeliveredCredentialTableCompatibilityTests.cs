using Azure;
using Azure.Data.Tables;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Niobium.Database.StorageTable;

namespace Niobium.Identity.API.Core.Tests;

/// <summary>Disposable loopback adapter compatibility only; no login, actual credential or migration.</summary>
[TestClass]
public sealed class DeliveredCredentialTableCompatibilityTests
{
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public Task ExplicitVersionedMergeOverwritesTheOpaqueFixtureAndStaleWriteLoses(bool semantic)
        => WithTablesAsync(semantic, async (logins, _, table, _) =>
        {
            string partition = Login.BuildPartitionKey(AuthenticationKind.Email, "fictional-adapter-app");
            const string row = "fictional-adapter-row";
            Guid user = new("11111111-1111-4111-8111-111111111111");
            Guid marker = new("22222222-2222-4222-8222-222222222222");
            DateTimeOffset original = new(2030, 1, 2, 3, 4, 5, TimeSpan.Zero);
            DeliveredCredentialRepresentation originalFixture = DeliveredCredentialRepresentation.FromEstablished(
                "fictional-adapter-operation", original, original.AddMinutes(-5), 2, original.AddMinutes(1), new string('A', 64));
            string initial = originalFixture.Serialize();
            string noVerifier = originalFixture.WithoutUsableVerifier().Serialize();

            // Only an invented string and metadata, not any real credential or active issuance.
            await table.AddEntityAsync(new TableEntity(partition, row)
            {
                ["User"] = user,
                ["RegistrationPending"] = false,
                ["RegistrationID"] = marker,
                ["Credentials"] = initial,
                ["FictionalUnrelated"] = "keep",
            });
            Login? current = await logins.RetrieveAsync(partition, row);
            Login? stale = await logins.RetrieveAsync(partition, row);
            Assert.IsNotNull(current);
            Assert.IsNotNull(stale);
            Assert.AreEqual(initial, current.Credentials);
            Assert.IsFalse(string.IsNullOrWhiteSpace(stale.ETag));
            Assert.AreNotEqual("*", stale.ETag);

            // The current mapper/merge does not clear a stored property by assigning null.
            current.Credentials = null;
            await logins.UpdateAsync(current, preconditionCheck: true, mergeIfExists: true);
            TableEntity nullControl = (await table.GetEntityAsync<TableEntity>(partition, row)).Value;
            Assert.AreEqual(initial, nullControl.GetString("Credentials"));
            Assert.AreEqual("keep", nullControl.GetString("FictionalUnrelated"));

            // A non-null outer string actually replaces the old invented value.
            current = await logins.RetrieveAsync(partition, row);
            Assert.IsNotNull(current);
            current.Credentials = noVerifier;
            await logins.UpdateAsync(current, preconditionCheck: true, mergeIfExists: true);
            TableEntity overwritten = (await table.GetEntityAsync<TableEntity>(partition, row)).Value;
            Assert.AreEqual(noVerifier, overwritten.GetString("Credentials"));
            Assert.IsFalse(overwritten.GetString("Credentials")!.Contains(new string('A', 64), StringComparison.Ordinal));
            Assert.AreEqual(DeliveredCredentialReadShape.KnownNoUsableVerifier,
                DeliveredCredentialRepresentation.Read(overwritten.GetString("Credentials"), out var restored));
            Assert.IsNotNull(restored);
            Assert.AreEqual(original, restored.OriginalIssuedAt);
            Assert.AreEqual(2, restored.SendCount);
            Assert.AreEqual(user, overwritten.GetGuid("User"));
            Assert.AreEqual(marker, overwritten.GetGuid("RegistrationID"));
            Assert.AreEqual(false, overwritten.GetBoolean("RegistrationPending"));
            Assert.AreEqual("keep", overwritten.GetString("FictionalUnrelated"));
            Assert.AreNotEqual(stale.ETag, overwritten.ETag.ToString());

            // The old exact observed version cannot reintroduce the invented value.
            stale.Credentials = initial;
            await AssertRejectedAsync(semantic,
                () => logins.UpdateAsync(stale, preconditionCheck: true, mergeIfExists: true),
                RepositoryFailureKind.StaleVersion, 412);
            TableEntity after = (await table.GetEntityAsync<TableEntity>(partition, row)).Value;
            Assert.AreEqual(noVerifier, after.GetString("Credentials"));
            Assert.AreEqual(overwritten.ETag, after.ETag);
            Assert.AreEqual(user, after.GetGuid("User"));
            Assert.AreEqual(marker, after.GetGuid("RegistrationID"));
            Assert.AreEqual("keep", after.GetString("FictionalUnrelated"));
        });

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public Task RawMissingPendingFlagAndExplicitFalseShareTypedDefaultButRemainDistinctEvidence(bool semantic)
        => WithTablesAsync(semantic, async (logins, _, table, users) =>
        {
            string partition = Login.BuildPartitionKey(AuthenticationKind.Email, "fictional-adapter-app");
            Guid user = new("33333333-3333-4333-8333-333333333333");
            Guid marker = new("44444444-4444-4444-8444-444444444444");
            string userPartition = User.BuildPartitionKey(user), userRow = User.BuildRowKey(user);
            // All three rows and the one candidate are invented in the disposable emulator.
            await users.AddEntityAsync(new TableEntity(userPartition, userRow) { ["RegistrationID"] = marker });
            await table.AddEntityAsync(new TableEntity(partition, "fictional-missing-flag") { ["User"] = user });
            await table.AddEntityAsync(new TableEntity(partition, "fictional-false-flag")
            {
                ["User"] = user, ["RegistrationPending"] = false,
            });
            await table.AddEntityAsync(new TableEntity(partition, "fictional-pending-reservation")
            {
                ["User"] = user, ["RegistrationPending"] = true, ["RegistrationID"] = marker,
            });

            Login? missing = await logins.RetrieveAsync(partition, "fictional-missing-flag");
            Login? explicitFalse = await logins.RetrieveAsync(partition, "fictional-false-flag");
            Login? pending = await logins.RetrieveAsync(partition, "fictional-pending-reservation");
            Assert.IsNotNull(missing);
            Assert.IsNotNull(explicitFalse);
            Assert.IsNotNull(pending);
            Assert.IsFalse(missing.RegistrationPending);
            Assert.IsFalse(explicitFalse.RegistrationPending);
            Assert.IsTrue(pending.RegistrationPending);

            TableEntity rawMissing = (await table.GetEntityAsync<TableEntity>(partition, "fictional-missing-flag")).Value;
            TableEntity rawFalse = (await table.GetEntityAsync<TableEntity>(partition, "fictional-false-flag")).Value;
            TableEntity rawPending = (await table.GetEntityAsync<TableEntity>(partition, "fictional-pending-reservation")).Value;
            TableEntity rawUser = (await users.GetEntityAsync<TableEntity>(userPartition, userRow)).Value;
            Assert.IsFalse(rawMissing.ContainsKey("RegistrationPending"));
            Assert.IsTrue(rawFalse.ContainsKey("RegistrationPending"));
            Assert.AreEqual(false, rawFalse.GetBoolean("RegistrationPending"));
            Assert.AreEqual(userRow, rawUser.RowKey);
            Assert.AreEqual(userPartition, rawUser.PartitionKey);

            // Test-only projection of exact observed raw fields. No account or
            // migration decision follows from these compatibility labels.
            LegacyUserObservation observed = LegacyUserObservation.ConfirmedPresent(user,
                LegacyGuidField.Present(Guid.Parse(rawUser.RowKey)), RawGuid(rawUser, "RegistrationID"));
            Assert.AreEqual(LegacyRegistrationEvidenceShape.PreMarkerLinkMatchingUserShape,
                LegacyRegistrationEvidenceClassifier.Inspect(RawPending(rawMissing), RawGuid(rawMissing, "RegistrationID"),
                    RawGuid(rawMissing, "User"), observed));
            Assert.AreEqual(LegacyRegistrationEvidenceShape.NonPendingLinkMatchingUserShape,
                LegacyRegistrationEvidenceClassifier.Inspect(RawPending(rawFalse), RawGuid(rawFalse, "RegistrationID"),
                    RawGuid(rawFalse, "User"), observed));
            Assert.AreEqual(LegacyRegistrationEvidenceShape.PendingReservationMarkerMatchedUserShape,
                LegacyRegistrationEvidenceClassifier.Inspect(RawPending(rawPending), RawGuid(rawPending, "RegistrationID"),
                    RawGuid(rawPending, "User"), observed));
        });

    private static async Task AssertRejectedAsync(bool semantic, Func<Task> write,
        RepositoryFailureKind kind, int status)
    {
        if (semantic)
        {
            RepositoryFailureException rejection = await Assert.ThrowsAsync<RepositoryFailureException>(write);
            Assert.AreEqual(kind, rejection.Kind);
            Assert.AreEqual(RepositoryWriteOutcome.NotCommitted, rejection.WriteOutcome);
        }
        else
        {
            RequestFailedException rejection = await Assert.ThrowsAsync<RequestFailedException>(write);
            Assert.AreEqual(status, rejection.Status);
        }
    }

    private static LegacyGuidField RawGuid(TableEntity entity, string name) =>
        !entity.TryGetValue(name, out object? value) ? LegacyGuidField.Missing
        : value is Guid id ? LegacyGuidField.Present(id) : LegacyGuidField.Invalid;

    private static LegacyPendingField RawPending(TableEntity entity) =>
        !entity.TryGetValue("RegistrationPending", out object? value) ? LegacyPendingField.Missing
        : value is bool flag ? (flag ? LegacyPendingField.True : LegacyPendingField.False)
        : LegacyPendingField.Invalid;

    private static async Task WithTablesAsync(bool semantic,
        Func<IRepository<Login>, IRepository<User>, TableClient, TableClient, Task> scenario)
    {
        if (Environment.GetEnvironmentVariable("IDENTITY_AZURITE") != "true")
            Assert.Inconclusive("Run only with the explicitly enabled disposable loopback Azurite.");
        // Same fixed local-development emulator route as existing repository tests.
        // Never accept an ambient connection string or actual storage account.
        TableClientOptions options = new();
        if (semantic)
            options.Retry.MaxRetries = 0;
        TableServiceClient storage = new("UseDevelopmentStorage=true", options);
        if (!storage.Uri.IsLoopback || storage.Uri.Port != 10002 || storage.Uri.Scheme != Uri.UriSchemeHttp)
            throw new InvalidOperationException("Only the documented loopback Table emulator is allowed.");
        string loginTable = $"HeldAdapterLogin{Guid.NewGuid():N}", userTable = $"HeldAdapterUser{Guid.NewGuid():N}";
        await storage.CreateTableAsync(loginTable);
        bool userTableCreated = false;
        try
        {
            await storage.CreateTableAsync(userTable);
            userTableCreated = true;
            Mock<IAzureTableClientFactory> factory = new(MockBehavior.Strict);
            // Only this isolated local fixture selects a mode. Legacy keeps
            // the SDK defaults; true uses the exact zero-retry client above.
            factory.SetupGet(f => f.ReportSemanticFailures).Returns(semantic);
            factory.SetupGet(f => f.GuaranteesSingleAttemptWrites).Returns(semantic);
            foreach (string selected in new[] { loginTable, userTable })
                factory.Setup(f => f.CreateClientAsync(It.IsAny<IEnumerable<DatabasePermissions>>(), selected,
                    It.IsAny<string?>(), It.IsAny<CancellationToken>())).ReturnsAsync(storage);
            var logins = new CloudTableRepository<Login>(factory.Object, NullLogger<CloudTableRepository<Login>>.Instance)
                { TableName = loginTable };
            var users = new CloudTableRepository<User>(factory.Object, NullLogger<CloudTableRepository<User>>.Instance)
                { TableName = userTable };
            await scenario(logins, users, storage.GetTableClient(loginTable), storage.GetTableClient(userTable));
        }
        finally
        {
            try
            {
                if (userTableCreated)
                    await storage.DeleteTableAsync(userTable);
            }
            finally
            {
                await storage.DeleteTableAsync(loginTable);
            }
        }
    }
}
