using Azure;
using Azure.Data.Tables;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Niobium.Database.StorageTable;

namespace Niobium.Identity.API.Core.Tests;

/// <summary>Current typed model adapter parity in an explicitly enabled disposable local emulator.</summary>
[TestClass]
public sealed class CurrentTrackableRepositoryCompatibilityTests
{
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public Task CurrentTrackableModelsPreserveCreatedAndExactConditionalWinner(bool semantic)
        => WithTablesAsync(semantic, async (logins, users, table, rawUsers) =>
        {
            string partition = Login.BuildPartitionKey(AuthenticationKind.Email, "fictional-typed-app");
            const string row = "fictional-typed-row";
            Guid fictionalUser = new("55555555-5555-4555-8555-555555555555");
            string userPartition = User.BuildPartitionKey(fictionalUser), userRow = User.BuildRowKey(fictionalUser);
            // Test-only local model fields. No credential, proof, account linkage or runtime action.
            Assert.IsNull(await logins.RetrieveAsync(partition, row));
            Assert.IsNull(await users.RetrieveAsync(userPartition, userRow));

            Login login = new() { PartitionKey = partition, RowKey = row, User = Guid.Empty, AttemptsLeft = 1 };
            Assert.IsNull(login.Created);
            DateTimeOffset before = DateTimeOffset.UtcNow;
            await logins.CreateAsync(login, replaceIfExist: false);
            DateTimeOffset after = DateTimeOffset.UtcNow;
            Assert.IsTrue(login.Created >= before && login.Created <= after);
            Login? read = await logins.RetrieveAsync(partition, row);
            Login? stale = await logins.RetrieveAsync(partition, row);
            Assert.IsNotNull(read); Assert.IsNotNull(stale);
            TableEntity raw = (await table.GetEntityAsync<TableEntity>(partition, row)).Value;
            Assert.AreEqual(partition, read.PartitionKey); Assert.AreEqual(row, read.RowKey);
            Assert.IsNotNull(read.Created);
            Assert.AreEqual(raw.GetDateTimeOffset("Created"), read.Created);
            Assert.AreEqual(read.Created, stale.Created);
            Assert.AreEqual(Guid.Empty, read.User);
            Assert.AreEqual(1, read.AttemptsLeft);
            Assert.IsFalse(read.RegistrationPending);
            Assert.IsNull(read.RegistrationID);
            Assert.IsNull(read.Credentials);
            Assert.AreEqual(raw.ETag.ToString(), read.ETag);
            Assert.IsFalse(string.IsNullOrWhiteSpace(read.ETag));
            Assert.AreNotEqual("*", read.ETag);
            DateTimeOffset originalCreated = read.Created.Value;
            string originalTag = raw.ETag.ToString();

            DateTimeOffset explicitCreated = new(2030, 1, 2, 3, 4, 5, TimeSpan.Zero);
            User user = new() { Prefix = userPartition, ID = fictionalUser, Created = explicitCreated };
            await users.CreateAsync(user, replaceIfExist: false);
            User? storedUser = await users.RetrieveAsync(userPartition, userRow);
            Assert.IsNotNull(storedUser);
            TableEntity originalUser = (await rawUsers.GetEntityAsync<TableEntity>(userPartition, userRow)).Value;
            Assert.AreEqual(userPartition, storedUser.Prefix);
            Assert.AreEqual(fictionalUser, storedUser.ID);
            Assert.AreEqual(explicitCreated, user.Created);
            Assert.AreEqual(explicitCreated, storedUser.Created);
            Assert.AreEqual(explicitCreated, originalUser.GetDateTimeOffset("Created"));
            Assert.AreEqual(originalUser.ETag.ToString(), storedUser.ETag);
            Assert.IsFalse(string.IsNullOrWhiteSpace(storedUser.ETag));
            Assert.AreNotEqual("*", storedUser.ETag);

            // Both conditional creates retain the exact original row on duplicate.
            var duplicateLogin = new Login { PartitionKey = partition, RowKey = row, User = Guid.Empty,
                Created = explicitCreated, AttemptsLeft = 9 };
            await AssertRejectedAsync(semantic, () => logins.CreateAsync(duplicateLogin, replaceIfExist: false),
                RepositoryFailureKind.AlreadyExists, 409);
            var duplicateUser = new User { Prefix = userPartition, ID = fictionalUser,
                Created = explicitCreated.AddDays(1), Disabled = true };
            await AssertRejectedAsync(semantic, () => users.CreateAsync(duplicateUser, replaceIfExist: false),
                RepositoryFailureKind.AlreadyExists, 409);
            TableEntity stillUser = (await rawUsers.GetEntityAsync<TableEntity>(userPartition, userRow)).Value;
            Assert.AreEqual(originalUser.ETag, stillUser.ETag);
            Assert.AreEqual(explicitCreated, stillUser.GetDateTimeOffset("Created"));
            Assert.AreEqual(false, stillUser.GetBoolean("Disabled"));
            TableEntity afterDuplicate = (await table.GetEntityAsync<TableEntity>(partition, row)).Value;
            Assert.AreEqual(originalTag, afterDuplicate.ETag.ToString());
            Assert.AreEqual(originalCreated, afterDuplicate.GetDateTimeOffset("Created"));
            Assert.AreEqual(1, afterDuplicate.GetInt32("AttemptsLeft"));

            // An ordinary conditional merge keeps Created; a stale one cannot replace it.
            read.AttemptsLeft = 2;
            await logins.UpdateAsync(read, preconditionCheck: true, mergeIfExists: true);
            TableEntity winner = (await table.GetEntityAsync<TableEntity>(partition, row)).Value;
            Assert.AreNotEqual(originalTag, winner.ETag.ToString());
            Assert.AreEqual(originalCreated, winner.GetDateTimeOffset("Created"));
            Assert.AreEqual(2, winner.GetInt32("AttemptsLeft"));
            stale.AttemptsLeft = 9;
            await AssertRejectedAsync(semantic,
                () => logins.UpdateAsync(stale, preconditionCheck: true, mergeIfExists: true),
                RepositoryFailureKind.StaleVersion, 412);
            Login? final = await logins.RetrieveAsync(partition, row);
            Assert.IsNotNull(final);
            TableEntity finalRaw = (await table.GetEntityAsync<TableEntity>(partition, row)).Value;
            Assert.AreEqual(winner.ETag, finalRaw.ETag);
            Assert.AreEqual(winner.ETag.ToString(), final.ETag);
            Assert.AreEqual(originalCreated, final.Created);
            Assert.AreEqual(originalCreated, finalRaw.GetDateTimeOffset("Created"));
            Assert.AreEqual(2, final.AttemptsLeft);
            Assert.AreEqual(Guid.Empty, final.User);
            Assert.IsNull(final.RegistrationID);
            Assert.IsNull(final.Credentials);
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
