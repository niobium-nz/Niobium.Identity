using Azure;
using Azure.Core.Pipeline;
using Azure.Data.Tables;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Niobium.Database.StorageTable;

namespace Niobium.Identity.API.Core.Tests;

/// <summary>Actual signed generic repository against only an explicitly enabled own disposable loopback emulator.</summary>
/// <remarks>The local factory alone selects semantic mode. No registered host, real credential, data, adapter binding or login.</remarks>
[TestClass]
public sealed class SemanticDeliveredRepositoryCompatibilityTests
{
    private const string LoginPartition = "fictional-semantic-login";
    private static readonly Guid FictionalUser = new("11111111-1111-4111-8111-111111111111");
    private static readonly Guid FictionalMarker = new("22222222-2222-4222-8222-222222222222");
    private static readonly DateTimeOffset Original = new(2030, 1, 2, 3, 4, 5, TimeSpan.Zero);
    private static readonly string[] AbsentLoginFields = ["RegistrationPending", "RegistrationID", "AttemptsLeft", "Credentials"];
    private static readonly string[] MalformedLoginFields = ["User", "RegistrationPending", "RegistrationID", "AttemptsLeft"];

    [TestMethod]
    public Task GenericPointReadPreservesExactRawPresenceAndMalformedFieldTypes()
        => WithTablesAsync(async fixture =>
        {
            // Seed only invented rows through the disposable emulator fixture.
            await fixture.RawLogin.AddEntityAsync(new TableEntity(LoginPartition, "omitted")
            { ["User"] = Guid.Empty, ["FictionalUnrelated"] = "keep" });
            await fixture.RawLogin.AddEntityAsync(new TableEntity(LoginPartition, "present")
            {
                ["User"] = FictionalUser, ["RegistrationPending"] = false, ["RegistrationID"] = FictionalMarker,
                ["AttemptsLeft"] = 0, ["Credentials"] = string.Empty,
            });
            await fixture.RawLogin.AddEntityAsync(new TableEntity(LoginPartition, "malformed")
            {
                ["User"] = "invented-wrong-type", ["RegistrationPending"] = "invented-wrong-type",
                ["RegistrationID"] = "invented-wrong-type", ["AttemptsLeft"] = "invented-wrong-type", ["Credentials"] = 12,
            });
            Dictionary<string, object>? absent = await fixture.Logins.RetrieveAsync(LoginPartition, "omitted");
            Dictionary<string, object>? present = await fixture.Logins.RetrieveAsync(LoginPartition, "present");
            Dictionary<string, object>? malformed = await fixture.Logins.RetrieveAsync(LoginPartition, "malformed");
            Assert.IsNotNull(absent); Assert.IsNotNull(present); Assert.IsNotNull(malformed);
            ExactKeyAndTag(absent, LoginPartition, "omitted", (await fixture.RawLogin.GetEntityAsync<TableEntity>(LoginPartition, "omitted")).Value);
            ExactKeyAndTag(present, LoginPartition, "present", (await fixture.RawLogin.GetEntityAsync<TableEntity>(LoginPartition, "present")).Value);
            ExactKeyAndTag(malformed, LoginPartition, "malformed", (await fixture.RawLogin.GetEntityAsync<TableEntity>(LoginPartition, "malformed")).Value);
            Assert.AreEqual(Guid.Empty, absent["User"]);
            foreach (string field in AbsentLoginFields)
                Assert.IsFalse(absent.ContainsKey(field));
            Assert.AreEqual(FictionalUser, present["User"]); Assert.AreEqual(false, present["RegistrationPending"]);
            Assert.AreEqual(FictionalMarker, present["RegistrationID"]); Assert.AreEqual(0, present["AttemptsLeft"]);
            Assert.AreEqual(string.Empty, present["Credentials"]);
            foreach (string field in MalformedLoginFields)
                Assert.AreEqual("invented-wrong-type", malformed[field]);
            Assert.AreEqual(12, malformed["Credentials"]);

            string userPartition = User.BuildPartitionKey(FictionalUser), userRow = User.BuildRowKey(FictionalUser);
            await fixture.RawUser.AddEntityAsync(new TableEntity(userPartition, userRow));
            await fixture.RawUser.AddEntityAsync(new TableEntity(userPartition, "present")
            { ["Disabled"] = false, ["RegistrationID"] = FictionalMarker });
            await fixture.RawUser.AddEntityAsync(new TableEntity(userPartition, "disabled")
            { ["Disabled"] = true });
            await fixture.RawUser.AddEntityAsync(new TableEntity(userPartition, "malformed")
            { ["Disabled"] = "invented-wrong-type", ["RegistrationID"] = "invented-wrong-type" });
            var userAbsent = await fixture.Users.RetrieveAsync(userPartition, userRow);
            var userPresent = await fixture.Users.RetrieveAsync(userPartition, "present");
            var userDisabled = await fixture.Users.RetrieveAsync(userPartition, "disabled");
            var userMalformed = await fixture.Users.RetrieveAsync(userPartition, "malformed");
            Assert.IsNotNull(userAbsent); Assert.IsNotNull(userPresent); Assert.IsNotNull(userDisabled); Assert.IsNotNull(userMalformed);
            ExactKeyAndTag(userAbsent, userPartition, userRow, (await fixture.RawUser.GetEntityAsync<TableEntity>(userPartition, userRow)).Value);
            ExactKeyAndTag(userPresent, userPartition, "present", (await fixture.RawUser.GetEntityAsync<TableEntity>(userPartition, "present")).Value);
            ExactKeyAndTag(userDisabled, userPartition, "disabled", (await fixture.RawUser.GetEntityAsync<TableEntity>(userPartition, "disabled")).Value);
            ExactKeyAndTag(userMalformed, userPartition, "malformed", (await fixture.RawUser.GetEntityAsync<TableEntity>(userPartition, "malformed")).Value);
            Assert.IsFalse(userAbsent.ContainsKey("Disabled")); Assert.IsFalse(userAbsent.ContainsKey("RegistrationID"));
            Assert.AreEqual(false, userPresent["Disabled"]); Assert.AreEqual(FictionalMarker, userPresent["RegistrationID"]);
            Assert.AreEqual(true, userDisabled["Disabled"]); Assert.IsFalse(userDisabled.ContainsKey("RegistrationID"));
            Assert.AreEqual("invented-wrong-type", userMalformed["Disabled"]); Assert.AreEqual("invented-wrong-type", userMalformed["RegistrationID"]);
            // This is raw presence/type evidence, never an active account or model interpretation.
            fixture.Factory.Verify(f => f.CreateClientAsync(It.Is<IEnumerable<DatabasePermissions>>(p => p.SequenceEqual(new[] { DatabasePermissions.Query })),
                fixture.RawLogin.Name, LoginPartition, It.IsAny<CancellationToken>()), Times.Exactly(3));
            fixture.Factory.Verify(f => f.CreateClientAsync(It.Is<IEnumerable<DatabasePermissions>>(p => p.SequenceEqual(new[] { DatabasePermissions.Query })),
                fixture.RawUser.Name, userPartition, It.IsAny<CancellationToken>()), Times.Exactly(4));
        });

    [TestMethod]
    public Task SemanticPointMissingRowAndMissingTableAreDistinctAndCancellationRemainsCancellation()
        => WithTablesAsync(async fixture =>
        {
            Assert.IsNull(await fixture.Logins.RetrieveAsync(LoginPartition, "absent"));
            RepositoryFailureException missingTable = await Assert.ThrowsAsync<RepositoryFailureException>(() =>
                fixture.Missing.RetrieveAsync(LoginPartition, "absent"));
            Assert.AreEqual(RepositoryFailureKind.Unavailable, missingTable.Kind);
            Assert.AreEqual(RepositoryWriteOutcome.NotApplicable, missingTable.WriteOutcome);
            fixture.Factory.Verify(f => f.CreateClientAsync(It.Is<IEnumerable<DatabasePermissions>>(p => p.SequenceEqual(new[] { DatabasePermissions.Query })),
                fixture.RawLogin.Name, LoginPartition, It.IsAny<CancellationToken>()), Times.Once);
            fixture.Factory.Verify(f => f.CreateClientAsync(It.Is<IEnumerable<DatabasePermissions>>(p => p.SequenceEqual(new[] { DatabasePermissions.Query })),
                fixture.MissingName, LoginPartition, It.IsAny<CancellationToken>()), Times.Once);
            using CancellationTokenSource cancellation = new(); cancellation.Cancel();
            await Assert.ThrowsAsync<OperationCanceledException>(() =>
                fixture.Logins.RetrieveAsync(LoginPartition, "absent", cancellationToken: cancellation.Token));
        });

    [TestMethod]
    public Task SparseCredentialMergePreservesOmittedMarkersAndTypedStaleAndDuplicateOutcomes()
        => WithTablesAsync(async fixture =>
        {
            const string row = "fictional-sparse";
            var active = DeliveredCredentialRepresentation.FromEstablished("fictional-semantic-operation", Original, Original, 1,
                Original.AddMinutes(1), new string('A', 64));
            string initial = active.Serialize(), inactive = active.WithoutUsableVerifier().Serialize();
            await fixture.RawLogin.AddEntityAsync(new TableEntity(LoginPartition, row)
            { ["User"] = Guid.Empty, ["Credentials"] = initial, ["AttemptsLeft"] = 5, ["FictionalUnrelated"] = "keep" });
            var read = await fixture.Logins.RetrieveAsync(LoginPartition, row);
            Assert.IsNotNull(read); string etag = ExactKeyAndTag(read, LoginPartition, row,
                (await fixture.RawLogin.GetEntityAsync<TableEntity>(LoginPartition, row)).Value);
            Assert.IsFalse(read.ContainsKey("RegistrationPending")); Assert.IsFalse(read.ContainsKey("RegistrationID"));
            Assert.AreEqual(initial, read["Credentials"]); Assert.AreEqual(5, read["AttemptsLeft"]);
            Dictionary<string, object> sparse = new()
            {
                ["PartitionKey"] = LoginPartition, ["RowKey"] = row, ["ETag"] = etag,
                ["Credentials"] = inactive, ["AttemptsLeft"] = 0,
            };
            await fixture.Logins.UpdateAsync(sparse, preconditionCheck: true, mergeIfExists: true);
            var changed = await fixture.Logins.RetrieveAsync(LoginPartition, row);
            Assert.IsNotNull(changed); var raw = (await fixture.RawLogin.GetEntityAsync<TableEntity>(LoginPartition, row)).Value;
            string after = ExactKeyAndTag(changed, LoginPartition, row, raw);
            Assert.AreNotEqual(etag, after);
            Assert.AreEqual(inactive, changed["Credentials"]); Assert.AreEqual(0, changed["AttemptsLeft"]);
            Assert.AreEqual(Guid.Empty, changed["User"]); Assert.AreEqual("keep", changed["FictionalUnrelated"]);
            Assert.IsFalse(changed.ContainsKey("RegistrationPending")); Assert.IsFalse(changed.ContainsKey("RegistrationID"));
            Assert.IsFalse(raw.ContainsKey("RegistrationPending")); Assert.IsFalse(raw.ContainsKey("RegistrationID"));
            // Existing positively observed obsolete ETag must not overwrite the winner.
            sparse["ETag"] = etag; sparse["Credentials"] = initial; sparse["AttemptsLeft"] = 5;
            var stale = await Assert.ThrowsAsync<RepositoryFailureException>(() => fixture.Logins.UpdateAsync(sparse, preconditionCheck: true, mergeIfExists: true));
            Assert.AreEqual(RepositoryFailureKind.StaleVersion, stale.Kind); Assert.AreEqual(RepositoryWriteOutcome.NotCommitted, stale.WriteOutcome);
            Dictionary<string, object> duplicate = new()
            { ["PartitionKey"] = LoginPartition, ["RowKey"] = row, ["Credentials"] = initial, ["AttemptsLeft"] = 5 };
            var conflict = await Assert.ThrowsAsync<RepositoryFailureException>(() => fixture.Logins.CreateAsync(duplicate, replaceIfExist: false));
            Assert.AreEqual(RepositoryFailureKind.AlreadyExists, conflict.Kind); Assert.AreEqual(RepositoryWriteOutcome.NotCommitted, conflict.WriteOutcome);
            var final = await fixture.Logins.RetrieveAsync(LoginPartition, row);
            Assert.IsNotNull(final); var finalRaw = (await fixture.RawLogin.GetEntityAsync<TableEntity>(LoginPartition, row)).Value;
            Assert.AreEqual(after, ExactKeyAndTag(final, LoginPartition, row, finalRaw));
            Assert.AreEqual(inactive, final["Credentials"]); Assert.AreEqual(0, final["AttemptsLeft"]);
            Assert.AreEqual(Guid.Empty, final["User"]); Assert.AreEqual("keep", final["FictionalUnrelated"]);
            Assert.IsFalse(final.ContainsKey("RegistrationPending")); Assert.IsFalse(final.ContainsKey("RegistrationID"));
        });

    private static string ExactKeyAndTag(Dictionary<string, object> row, string partition, string key, TableEntity raw)
    {
        Assert.AreEqual(partition, row["PartitionKey"]); Assert.AreEqual(key, row["RowKey"]);
        Assert.IsInstanceOfType<string>(row[Niobium.Database.StorageTable.Constants.AzureTableETagKey]);
        string tag = (string)row[Niobium.Database.StorageTable.Constants.AzureTableETagKey];
        Assert.IsFalse(string.IsNullOrWhiteSpace(tag)); Assert.AreNotEqual("*", tag); Assert.AreEqual(raw.ETag.ToString(), tag);
        return tag;
    }

    internal sealed class Fixture(TableServiceClient storage, string login, string user, string missing)
    {
        internal readonly Mock<IAzureTableClientFactory> Factory = new(MockBehavior.Strict);
        internal readonly TableClient RawLogin = storage.GetTableClient(login);
        internal readonly TableClient RawUser = storage.GetTableClient(user);
        internal CloudTableRepository<Dictionary<string, object>> Logins => Repository(login);
        internal CloudTableRepository<Dictionary<string, object>> Users => Repository(user);
        internal string MissingName => missing;
        internal CloudTableRepository<Dictionary<string, object>> Missing => Repository(missing);
        internal void Configure()
        {
            Factory.SetupGet(f => f.ReportSemanticFailures).Returns(true);
            // The same actual local SDK client has retries disabled; the
            // single-attempt write claim is only for this isolated fixture.
            Factory.SetupGet(f => f.GuaranteesSingleAttemptWrites).Returns(true);
            foreach (string table in new[] { login, user, missing })
                Factory.Setup(f => f.CreateClientAsync(It.IsAny<IEnumerable<DatabasePermissions>>(), table,
                    It.IsAny<string?>(), It.IsAny<CancellationToken>())).ReturnsAsync(storage);
        }
        private CloudTableRepository<Dictionary<string, object>> Repository(string table) =>
            new(Factory.Object, NullLogger<CloudTableRepository<Dictionary<string, object>>>.Instance) { TableName = table };
    }

    internal static async Task WithTablesAsync(Func<Fixture, Task> scenario, HttpPipelinePolicy? interceptor = null)
    {
        if (Environment.GetEnvironmentVariable("IDENTITY_AZURITE") != "true")
            Assert.Inconclusive("Run only with explicitly enabled own disposable loopback Azurite.");
        TableClientOptions options = new(); options.Retry.MaxRetries = 0;
        if (interceptor is not null)
            options.AddPolicy(interceptor, Azure.Core.HttpPipelinePosition.PerRetry);
        TableServiceClient storage = new("UseDevelopmentStorage=true", options);
        if (!storage.Uri.IsLoopback || storage.Uri.Port != 10002 || storage.Uri.Scheme != Uri.UriSchemeHttp)
            throw new InvalidOperationException("Only the documented loopback Table emulator is allowed.");
        string login = $"HeldSemanticLogin{Guid.NewGuid():N}", user = $"HeldSemanticUser{Guid.NewGuid():N}", missing = $"HeldSemanticMissing{Guid.NewGuid():N}";
        await storage.CreateTableAsync(login); bool userCreated = false;
        try
        {
            await storage.CreateTableAsync(user); userCreated = true;
            Fixture fixture = new(storage, login, user, missing); fixture.Configure(); await scenario(fixture);
        }
        finally
        {
            try { if (userCreated) await storage.DeleteTableAsync(user); }
            finally { await storage.DeleteTableAsync(login); }
        }
    }
}
