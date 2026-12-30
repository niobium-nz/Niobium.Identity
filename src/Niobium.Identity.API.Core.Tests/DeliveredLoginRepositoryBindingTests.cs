using Azure.Core;
using Azure.Core.Pipeline;
using Azure.Data.Tables;
using Moq;
using Niobium.Database.StorageTable;
using Tables = Niobium.Identity.API.Core.Tests.SemanticDeliveredRepositoryCompatibilityTests;

namespace Niobium.Identity.API.Core.Tests;

public sealed partial class TOTPLoginLifecycleTests
{
    // Redirect only the logical table names. The application uses its normal
    // signed repositories, SDK, and single-attempt conditional writes.
    private sealed class BoundLogin
    {
        internal readonly FictionalPolicy Policy = new();
        internal readonly FictionalChannel Channel = new();
        internal readonly ManualClock Clock = new() { Now = Start.AddTicks(1234567) };
        private readonly Tables.Fixture tables;

        internal BoundLogin(Tables.Fixture tables)
        {
            this.tables = tables;
            Mock<TableServiceClient> service = new(MockBehavior.Strict);
            service.Setup(s => s.GetTableClient(nameof(Login))).Returns(tables.RawLogin);
            service.Setup(s => s.GetTableClient(nameof(User))).Returns(tables.RawUser);
            foreach (string table in new[] { nameof(Login), nameof(User) })
                tables.Factory.Setup(f => f.CreateClientAsync(It.IsAny<IEnumerable<DatabasePermissions>>(), table,
                    It.IsAny<string?>(), It.IsAny<CancellationToken>())).ReturnsAsync(service.Object);
        }

        private TOTPLoginLifecycle Operation() =>
            TOTPLoginLifecycle.ForRepository(tables.Factory.Object, Policy, Channel, Clock, CancellationToken.None);

        internal Task<AppLoginLifecycleResult> Request(string address = Mailbox) =>
            Operation().RequestEmailAsync(App, address, CancellationToken.None);

        internal Task<AppLoginLifecycleResult> Verify(string address = Mailbox, Guid? app = null) =>
            Operation().VerifyEmailAsync(app ?? App, address, FictionalCode, CancellationToken.None);

        internal async Task<TableEntity> ReadLogin(string address = Mailbox) =>
            (await tables.RawLogin.GetEntityAsync<TableEntity>(Key(App).Partition, address)).Value;

        internal async Task<List<TableEntity>> Users()
        {
            List<TableEntity> rows = [];
            await foreach (var row in tables.RawUser.QueryAsync<TableEntity>()) rows.Add(row);
            return rows;
        }
    }

    [TestMethod]
    public Task BoundRepositoryCreatesOneUserAndPreservesCommittedLinkAcrossRequests() =>
        Tables.WithTablesAsync(async tables =>
        {
            BoundLogin login = new(tables);
            Assert.AreEqual(LoginLifecycleStatus.DeliveryAccepted, (await login.Request(Original)).Status);
            var first = await login.ReadLogin();
            Assert.AreEqual(Guid.Empty, first.GetGuid("User"));
            Assert.AreEqual(login.Clock.Now, first.GetDateTimeOffset("Created"));
            Assert.AreEqual(5, first.GetInt32("AttemptsLeft"));
            Assert.IsFalse(first.ContainsKey("RegistrationID") || first.ContainsKey("RegistrationPending") ||
                first.ContainsKey("TestEmailCode") || first.ContainsKey("Proof") || first.ContainsKey("Challenge"));
            Assert.AreEqual(DeliveredCredentialReadShape.KnownOpaqueVerifier,
                DeliveredCredentialRepresentation.Read(first.GetString("Credentials"), out var issued));
            Assert.AreEqual(login.Channel.Windows.Single().OperationId, issued!.OperationId);
            Assert.AreEqual(LoginLifecycleStatus.Limited, (await login.Request()).Status);
            Assert.AreEqual(LoginLifecycleStatus.Denied, (await login.Verify(app: OtherApp)).Status);
            Assert.IsEmpty(await login.Users());

            var result = await login.Verify(Original);
            Assert.AreEqual(LoginLifecycleStatus.VerifiedUserCandidate, result.Status);
            Assert.IsNotNull(result.User);
            Guid committed = result.User.Value;
            Assert.AreNotEqual(Guid.Empty, committed);
            var linked = await login.ReadLogin();
            Assert.AreEqual(committed, linked.GetGuid("User"));
            Assert.AreEqual(0, linked.GetInt32("AttemptsLeft"));
            Assert.AreEqual(DeliveredCredentialReadShape.KnownNoUsableVerifier,
                DeliveredCredentialRepresentation.Read(linked.GetString("Credentials"), out var spent));
            Assert.AreEqual(issued.OperationId, spent!.OperationId);
            Assert.AreEqual(LoginLifecycleStatus.Denied, (await login.Verify()).Status);
            var user = (await login.Users()).Single();
            Assert.AreEqual(User.BuildPartitionKey(committed), user.PartitionKey);
            Assert.AreEqual(User.BuildRowKey(committed), user.RowKey);
            Assert.IsFalse(user.ContainsKey("RegistrationID"));
            Assert.AreEqual(login.Clock.Now, user.GetDateTimeOffset("Created"));

            string passwordPartition = Login.BuildPartitionKey(AuthenticationKind.Username, App.ToKey());
            await tables.RawLogin.AddEntityAsync(new TableEntity(passwordPartition, Mailbox)
                { ["User"] = committed, ["Credentials"] = "fictional-password-representation" });
            Assert.AreEqual(LoginLifecycleStatus.DeliveryAccepted, (await login.Request()).Status);
            Assert.AreEqual(committed, (await login.Verify()).User);
            Assert.HasCount(1, await login.Users());
            var username = (await tables.RawLogin.GetEntityAsync<TableEntity>(passwordPartition, Mailbox)).Value;
            Assert.AreEqual(committed, username.GetGuid("User"));
            Assert.AreEqual("fictional-password-representation", username.GetString("Credentials"));
        });

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public Task BoundRepositoryKeepsMissingOrDisabledCommittedAccount(bool disabled) =>
        Tables.WithTablesAsync(async tables =>
        {
            BoundLogin login = new(tables);
            Assert.AreEqual(LoginLifecycleStatus.DeliveryAccepted, (await login.Request()).Status);
            var row = await login.ReadLogin();
            row["User"] = Candidate;
            await tables.RawLogin.UpdateEntityAsync(row, row.ETag);
            if (disabled)
                await tables.RawUser.AddEntityAsync(new TableEntity(User.BuildPartitionKey(Candidate), User.BuildRowKey(Candidate))
                    { ["Disabled"] = true });
            Assert.AreEqual(LoginLifecycleStatus.Denied, (await login.Verify()).Status);
            Assert.AreEqual(Candidate, (await login.ReadLogin()).GetGuid("User"));
            Assert.HasCount(disabled ? 1 : 0, await login.Users());
        });

    [TestMethod]
    [DataRow(false, false)]
    [DataRow(true, false)]
    [DataRow(true, true)]
    public Task BoundRepositoryRespectsExistingPendingMarkersDuringFreshVerification(bool existing, bool mismatched) =>
        Tables.WithTablesAsync(async tables =>
        {
            BoundLogin login = new(tables);
            Assert.AreEqual(LoginLifecycleStatus.DeliveryAccepted, (await login.Request()).Status);
            var row = await login.ReadLogin();
            row["User"] = Candidate;
            row["RegistrationPending"] = true;
            row["RegistrationID"] = Marker;
            await tables.RawLogin.UpdateEntityAsync(row, row.ETag);
            if (existing)
                await tables.RawUser.AddEntityAsync(new TableEntity(User.BuildPartitionKey(Candidate), User.BuildRowKey(Candidate))
                    { ["Disabled"] = false, ["RegistrationID"] = mismatched ? Guid.NewGuid() : Marker });
            var result = await login.Verify();
            Assert.AreEqual(mismatched ? LoginLifecycleStatus.Unavailable : LoginLifecycleStatus.VerifiedUserCandidate, result.Status);
            var final = await login.ReadLogin();
            Assert.AreEqual(Candidate, final.GetGuid("User"));
            Assert.AreEqual(mismatched, final.GetBoolean("RegistrationPending"));
            Assert.AreEqual(Marker, final.GetGuid("RegistrationID"));
            var user = (await login.Users()).Single();
            Assert.AreEqual(!mismatched, user.GetGuid("RegistrationID") == Marker);
        });

    [TestMethod]
    public Task BoundRepositoryMissingHistoricalCredentialDoesNotFallBackOrReplaceReservation() =>
        Tables.WithTablesAsync(async tables =>
        {
            BoundLogin login = new(tables);
            Assert.AreEqual(LoginLifecycleStatus.DeliveryAccepted, (await login.Request()).Status);
            var normalized = await login.ReadLogin();
            await tables.RawLogin.AddEntityAsync(new TableEntity(Key(App).Partition, Original)
            {
                ["User"] = Candidate, ["RegistrationPending"] = true, ["RegistrationID"] = Marker,
                ["WindowStart"] = Start, ["SentAt"] = Start, ["AttemptsLeft"] = 5, ["Sends"] = 1,
                ["EmailChallengeConsumed"] = false,
            });
            var original = await login.ReadLogin(Original);
            login.Clock.Now = Start.AddDays(1);
            Assert.AreEqual(LoginLifecycleStatus.Unavailable, (await login.Request(Original)).Status);
            Assert.AreEqual(LoginLifecycleStatus.Unavailable, (await login.Verify(Original)).Status);
            Assert.AreEqual(original.ETag, (await login.ReadLogin(Original)).ETag);
            Assert.AreEqual(normalized.ETag, (await login.ReadLogin()).ETag);
            Assert.IsEmpty(await login.Users());
            Assert.HasCount(1, login.Channel.Windows);
            Assert.AreEqual(0, login.Policy.CheckCalls);
        });

    [TestMethod]
    [DataRow(nameof(Login))]
    [DataRow(nameof(User))]
    public Task BoundRepositoryReadTimeoutIsUnknownAndCannotBecomeAbsence(string table) =>
        Tables.WithTablesAsync(async tables =>
        {
            BoundLogin login = new(tables);
            if (table == nameof(User))
                Assert.AreEqual(LoginLifecycleStatus.DeliveryAccepted, (await login.Request()).Status);
            tables.Factory.Setup(f => f.CreateClientAsync(
                It.Is<IEnumerable<DatabasePermissions>>(p => p.Single() == DatabasePermissions.Query),
                table, It.IsAny<string?>(), It.IsAny<CancellationToken>()))
                .ThrowsAsync(new TaskCanceledException("Simulated provider timeout."));
            var result = table == nameof(Login) ? await login.Request() : await login.Verify();
            Assert.AreEqual(LoginLifecycleStatus.Unavailable, result.Status);
            Assert.IsNull(result.User);
            if (table == nameof(Login))
            {
                Assert.IsEmpty(login.Channel.Windows);
                Assert.IsFalse((await tables.RawLogin.GetEntityIfExistsAsync<TableEntity>(Key(App).Partition, Mailbox)).HasValue);
            }
            else
            {
                Assert.AreEqual(Guid.Empty, (await login.ReadLogin()).GetGuid("User"));
                Assert.HasCount(1, await login.Users());
            }
        });

    [TestMethod]
    public Task BoundRepositoryLostDeliveryWriteResponseSpendsBudgetWithoutDispatch()
    {
        WriteInterruption policy = new();
        return Tables.WithTablesAsync(async tables =>
        {
            BoundLogin login = new(tables);
            policy.Arm(1, true, () => throw new IOException("Simulated lost response."));
            Assert.AreEqual(LoginLifecycleStatus.Unavailable, (await login.Request()).Status);
            Assert.AreEqual(LoginLifecycleStatus.Limited, (await login.Request()).Status);
            Assert.IsEmpty(login.Channel.Windows);
            login.Clock.Now = login.Clock.Now.AddMinutes(1);
            Assert.AreEqual(LoginLifecycleStatus.DeliveryAccepted, (await login.Request()).Status);
            Assert.AreEqual(DeliveredCredentialReadShape.KnownOpaqueVerifier,
                DeliveredCredentialRepresentation.Read((await login.ReadLogin()).GetString("Credentials"), out var current));
            Assert.AreEqual(2, current!.SendCount);
            Assert.AreEqual(current.OperationId, login.Channel.Windows.Single().OperationId);
            Assert.IsEmpty(await login.Users());
        }, policy);
    }

    // The interceptor is armed only after the disposable tables exist.
    // It can suspend one write or discard that write's real acknowledgement.
    private sealed class WriteInterruption : HttpPipelinePolicy
    {
        private int writes;
        private int target;
        private bool after;
        private Func<Task>? interrupt;

        internal void Arm(int write, bool afterResponse, Func<Task> action)
        {
            target = write;
            after = afterResponse;
            writes = 0;
            interrupt = action;
        }

        public override void Process(HttpMessage message, ReadOnlyMemory<HttpPipelinePolicy> pipeline) =>
            ProcessNext(message, pipeline);

        public override async ValueTask ProcessAsync(HttpMessage message, ReadOnlyMemory<HttpPipelinePolicy> pipeline)
        {
            Func<Task>? action = null;
            if (interrupt is not null && message.Request.Method != RequestMethod.Get &&
                message.Request.Method != RequestMethod.Delete && ++writes == target)
                action = Interlocked.Exchange(ref interrupt, null);
            if (action is not null && !after) await action();
            await ProcessNextAsync(message, pipeline);
            if (action is not null && after)
            {
                Assert.IsFalse(message.Response.IsError);
                await action();
            }
        }
    }

    [TestMethod]
    [DataRow(1, false)]
    [DataRow(1, true)]
    [DataRow(2, false)]
    [DataRow(2, true)]
    [DataRow(3, false)]
    [DataRow(3, true)]
    public Task BoundRepositoryInterruptedConsumeCreateOrLinkRetainsOnlyCommittedIdentity(int write, bool after)
    {
        WriteInterruption policy = new();
        return Tables.WithTablesAsync(async tables =>
        {
            BoundLogin login = new(tables);
            Assert.AreEqual(LoginLifecycleStatus.DeliveryAccepted, (await login.Request()).Status);
            policy.Arm(write, after, () => throw new IOException("Simulated interrupted Table operation."));
            var result = await login.Verify();
            Assert.AreEqual(LoginLifecycleStatus.Unavailable, result.Status);
            Assert.IsNull(result.User);
            bool consumed = write > 1 || after;
            bool created = write > 2 || (write == 2 && after);
            bool linked = write == 3 && after;
            var interrupted = await login.ReadLogin();
            Assert.AreEqual(consumed ? 0 : 5, interrupted.GetInt32("AttemptsLeft"));
            Assert.HasCount(created ? 1 : 0, await login.Users());
            Assert.AreEqual(linked, interrupted.GetGuid("User") != Guid.Empty);

            login.Clock.Now = login.Clock.Now.AddDays(1);
            Assert.AreEqual(LoginLifecycleStatus.DeliveryAccepted, (await login.Request()).Status);
            var next = await login.Verify();
            Assert.AreEqual(LoginLifecycleStatus.VerifiedUserCandidate, next.Status);
            Assert.AreEqual(next.User, (await login.ReadLogin()).GetGuid("User"));
            if (linked) Assert.AreEqual(interrupted.GetGuid("User"), next.User);
            Assert.HasCount(created && !linked ? 2 : 1, await login.Users());
        }, policy);
    }

    [TestMethod]
    [DataRow(1)]
    [DataRow(3)]
    public Task BoundRepositoryCompetingConsumptionOrResendCannotReuseLaterVersion(int write)
    {
        WriteInterruption policy = new();
        return Tables.WithTablesAsync(async tables =>
        {
            BoundLogin login = new(tables);
            Assert.AreEqual(LoginLifecycleStatus.DeliveryAccepted, (await login.Request()).Status);
            AppLoginLifecycleResult? winner = null;
            policy.Arm(write, false, async () =>
            {
                // Before the consume, a competitor wins the same issuance.
                // Before the link, a competitor issues and consumes a fresh one.
                if (write == 3)
                    Assert.AreEqual(LoginLifecycleStatus.DeliveryAccepted, (await login.Request()).Status);
                winner = await login.Verify();
            });
            var stale = await login.Verify();
            Assert.IsNull(stale.User);
            Assert.AreEqual(write == 1 ? LoginLifecycleStatus.Denied : LoginLifecycleStatus.Unavailable, stale.Status);
            Assert.AreEqual(LoginLifecycleStatus.VerifiedUserCandidate, winner?.Status);
            Assert.AreEqual(winner?.User, (await login.ReadLogin()).GetGuid("User"));
            Assert.HasCount(write == 1 ? 1 : 2, await login.Users());
        }, policy);
    }
}
