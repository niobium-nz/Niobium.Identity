using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Azure.Data.Tables;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Niobium.Database.StorageTable;
using Niobium.Platform.Identity;
using Tables = Niobium.Identity.API.Core.Tests.SemanticDeliveredRepositoryCompatibilityTests;

namespace Niobium.Identity.API.Core.Tests;

public sealed partial class TOTPLoginLifecycleTests
{
    private const string TestIP = "192.0.2.1";
    private const string Version = "W/\"local-user-version\"";
    private static string UsernamePartition => Login.BuildPartitionKey(AuthenticationKind.Username, App.ToKey());

    private static ServiceProvider IsolatedIssuer(bool compact = false, bool encrypted = false)
    {
        using RSA key = RSA.Create(2048);
        const string passcode = "fixture-only-signing-passcode";
        string publicKey = key.ExportSubjectPublicKeyInfoPem();
        string privateKey = encrypted
            ? key.ExportEncryptedPkcs8PrivateKeyPem(passcode,
                new PbeParameters(PbeEncryptionAlgorithm.Aes256Cbc, HashAlgorithmName.SHA256, 10000))
            : key.ExportPkcs8PrivateKeyPem();
        if (compact)
        {
            // Preserve exact PEM boundaries and remove only line breaks,
            // matching the checked-in ordinary PROD public setting format.
            publicKey = publicKey.Replace("\r", "", StringComparison.Ordinal).Replace("\n", "", StringComparison.Ordinal);
            privateKey = privateKey.Replace("\r", "", StringComparison.Ordinal).Replace("\n", "", StringComparison.Ordinal);
        }
        ServiceCollection services = new();
        services.AddIdentity(options =>
        {
            options.AccessTokenIssuer = options.IDTokenIssuer = "https://identity.example.invalid";
            options.AccessTokenAudience = "local";
            options.IDTokenPublicKey = publicKey;
            options.IDTokenPrivateKey = privateKey;
            options.IDTokenPrivateKeyPasscode = encrypted ? passcode : null;
        });
        return services.BuildServiceProvider();
    }

    private static Login InventedPassword(IConfigurationProvider configuration, string key)
    {
        Mock.Get(configuration).Setup(c => c.GetSettingAsStringAsync(
            PasswordLoginRequestHandler.SETTING_PASSWORD_HASH_KEY, true)).ReturnsAsync(key);
        return new Login
        {
            PartitionKey = UsernamePartition, RowKey = Login.BuildRowKey(FixtureUsername), User = Candidate,
            Credentials = Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(key),
                Encoding.UTF8.GetBytes(FixturePassword))),
        };
    }

    private sealed class LoginIssuer : IDisposable
    {
        private readonly GenericDomainRepository<AuthenticationDomain, User> domains;
        internal readonly Mock<IRepository<Login>> Logins = new(MockBehavior.Strict);
        internal readonly Mock<IRepository<User>> Users = new(MockBehavior.Strict);
        internal readonly Mock<IConfigurationProvider> Settings = new(MockBehavior.Strict);
        internal readonly Mock<ITokenBuilder> Builder = new(MockBehavior.Strict);
        internal readonly InteractiveAppLogin Subject;
        internal readonly Fixture Email = new();
        internal readonly List<string> Calls = [];
        internal Login? Linked;
        internal User? Account = new()
        {
            Prefix = User.BuildPartitionKey(Candidate), ID = Candidate, Disabled = false, ETag = Version,
        };
        internal Func<User, IEnumerable<User>> Audit = row => [row];
        internal Func<Task<string>>? Issue;

        internal LoginIssuer(ServiceProvider issuer)
        {
            Linked = InventedPassword(Settings.Object, Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)));
            Logins.Setup(l => l.RetrieveAsync(UsernamePartition, Login.BuildRowKey(FixtureUsername), null, It.IsAny<CancellationToken>()))
                .ReturnsAsync(() => { Calls.Add("password"); return Linked; });
            Users.Setup(u => u.RetrieveAsync(User.BuildPartitionKey(Candidate), User.BuildRowKey(Candidate), null, It.IsAny<CancellationToken>()))
                .ReturnsAsync(() => { Calls.Add("account"); return Account; });
            Users.Setup(u => u.UpdateAsync(It.IsAny<IEnumerable<User>>(), true, false, It.IsAny<CancellationToken>()))
                .Returns((IEnumerable<User> rows, bool _, bool _, CancellationToken _) =>
                {
                    Calls.Add("audit");
                    var row = rows.Single();
                    Assert.AreEqual(Candidate, row.ID);
                    Assert.AreEqual(TestIP, row.LastIP);
                    Assert.AreEqual(Version, row.ETag);
                    return Task.FromResult(Audit(row));
                });
            Builder.Setup(b => b.BuildAsync(App, Candidate.ToKey(), null, App.ToString("D"), null))
                .Returns(() =>
                {
                    Calls.Add("issue");
                    return Issue is null
                        ? issuer.GetRequiredService<ITokenBuilder>().BuildAsync(App, Candidate.ToKey(), audience: App.ToString("D"))
                        : Issue();
                });
            Lazy<IRepository<User>> repository = new(() => Users.Object);
            domains = new(() => new(repository, [], new(() => Builder.Object)), repository);
            Subject = new(new(new(() => Logins.Object), Settings.Object), new(() => domains), issuer.GetRequiredService<PrincipalParser>());
        }

        internal async Task<InteractiveAppLoginResult> SignIn(string? body = null, string? ip = TestIP,
            CancellationToken token = default)
        {
            using var json = JsonDocument.Parse(body ?? UsernameBody());
            return await Subject.AuthenticateAsync(App, json.RootElement, Email.NewWorker(), ip, token);
        }

        public void Dispose() => domains.Dispose();
    }

    [TestMethod]
    public async Task InteractiveAppLoginSignsOnceAfterAuditAndBearerDoesNotRenewOrWrite()
    {
        using var issuer = IsolatedIssuer();
        using LoginIssuer fixture = new(issuer);
        var result = await fixture.SignIn();
        Assert.AreEqual(AppLoginCandidateOutcome.AssertionIssued, result.Outcome);
        Assert.IsFalse(string.IsNullOrWhiteSpace(result.Assertion));
        Assert.AreEqual(nameof(InteractiveAppLoginResult), result.ToString());
        CollectionAssert.AreEqual(new[] { "password", "account", "audit", "issue" }, fixture.Calls);
        Assert.IsEmpty(fixture.Email.Store.Calls);
        fixture.Calls.Clear();
        Assert.AreEqual(AppLoginCheckOutcome.Rejected, await fixture.Subject.ValidateBearerAsync(OtherApp, result.Assertion, default));
        Assert.AreEqual(AppLoginCheckOutcome.Rejected, await fixture.Subject.ValidateBearerAsync(Guid.Empty, result.Assertion, default));
        Assert.AreEqual(AppLoginCheckOutcome.Rejected, await fixture.Subject.ValidateBearerAsync(App, "invalid", default));
        Assert.IsEmpty(fixture.Calls);
        Assert.AreEqual(AppLoginCheckOutcome.Confirmed, await fixture.Subject.ValidateBearerAsync(App, result.Assertion, default));
        fixture.Account!.Disabled = true;
        Assert.AreEqual(AppLoginCheckOutcome.Rejected, await fixture.Subject.ValidateBearerAsync(App, result.Assertion, default));
        fixture.Account = null;
        Assert.AreEqual(AppLoginCheckOutcome.Rejected, await fixture.Subject.ValidateBearerAsync(App, result.Assertion, default));
        CollectionAssert.AreEqual(new[] { "account", "account", "account" }, fixture.Calls);
    }

    [TestMethod]
    [DataRow(false, false)]
    [DataRow(true, false)]
    [DataRow(false, true)]
    [DataRow(true, true)]
    public async Task IndependentSigningInputsRequireTheMatchingConsumerVerifier(bool compact, bool encrypted)
    {
        // Both services use their own ephemeral local pair, the same fictional
        // authority and the normal shared assertion format. This is a configuration
        // compatibility fixture, not a deployed key replacement or rotation flow.
        using var previous = IsolatedIssuer();
        using var candidate = IsolatedIssuer(compact, encrypted);
        string assertion = await candidate.GetRequiredService<ITokenBuilder>()
            .BuildAsync(App, Candidate.ToKey(), audience: App.ToString("D"));
        PrincipalParser matching = candidate.GetRequiredService<PrincipalParser>();
        PrincipalParser different = previous.GetRequiredService<PrincipalParser>();
        var principal = await matching.ParseIdentityAssertionAsync(assertion, App.ToString("D"), default);
        Assert.IsTrue(principal.Identity?.IsAuthenticated == true);
        await Assert.ThrowsAsync<ApplicationException>(() =>
            different.ParseIdentityAssertionAsync(assertion, App.ToString("D"), default));
        await Assert.ThrowsAsync<ApplicationException>(() =>
            matching.ParseIdentityAssertionAsync(assertion, OtherApp.ToString("D"), default));
    }

    [TestMethod]
    public async Task InteractiveAppLoginRejectsEveryUnverifiedMethodAndNeverUsesFakeEnrollment()
    {
        using var issuer = IsolatedIssuer();
        foreach (string body in new[] { UsernameBody(true), UsernameBody(true, reverse: true) })
        {
            using LoginIssuer fixture = new(issuer);
            var result = await fixture.SignIn(body);
            Assert.AreEqual(AppLoginCandidateOutcome.Rejected, result.Outcome);
            Assert.IsNull(result.Assertion);
            CollectionAssert.AreEqual(new[] { "password", "account" }, fixture.Calls);
        }
        foreach (Action<LoginIssuer> change in new Action<LoginIssuer>[]
        {
            f => f.Linked = null, f => f.Linked!.Credentials = "wrong", f => f.Linked!.User = Guid.Empty,
            f => f.Linked!.RegistrationPending = true, f => f.Linked!.PartitionKey = Key(OtherApp).Partition,
            f => f.Linked!.RowKey = "different", f => f.Account = null, f => f.Account!.Disabled = true,
            f => f.Account!.ID = Guid.NewGuid(), f => f.Account!.Prefix = "mismatch", f => f.Account!.ETag = null,
            f => f.Account!.ETag = "*",
            f => f.Account = new User { Prefix = User.BuildPartitionKey(Candidate), ID = Candidate, ETag = Version },
        })
        {
            using LoginIssuer fixture = new(issuer);
            change(fixture);
            var result = await fixture.SignIn();
            Assert.IsTrue(result.Outcome is AppLoginCandidateOutcome.Rejected or AppLoginCandidateOutcome.Unavailable);
            Assert.IsNull(result.Assertion);
            Assert.IsFalse(fixture.Calls.Contains("audit") || fixture.Calls.Contains("issue"));
        }
    }

    [TestMethod]
    public async Task InteractiveAppLoginRequiresOneMatchingAuditAndPropagatesUncertainWritesAndCancellation()
    {
        using var issuer = IsolatedIssuer();
        foreach (Func<User, IEnumerable<User>> mutation in new Func<User, IEnumerable<User>>[]
        {
            _ => [], row => { row.LastIP = null; return [row]; },
            row => { row.Disabled = true; return [row]; },
        })
        {
            using LoginIssuer fixture = new(issuer) { Audit = mutation };
            var result = await fixture.SignIn();
            Assert.AreEqual(AppLoginCandidateOutcome.Unavailable, result.Outcome);
            Assert.IsNull(result.Assertion);
            CollectionAssert.AreEqual(new[] { "password", "account", "audit" }, fixture.Calls);
        }
        // GenericDomain's cache rejects two matching acknowledgements before it returns.
        using LoginIssuer duplicate = new(issuer) { Audit = row => [row, row] };
        await Assert.ThrowsAsync<InvalidOperationException>(() => duplicate.SignIn());
        CollectionAssert.AreEqual(new[] { "password", "account", "audit" }, duplicate.Calls);
        var unknown = new RepositoryFailureException(RepositoryFailureKind.Unavailable, RepositoryWriteOutcome.PossiblyCommitted);
        using LoginIssuer failed = new(issuer) { Audit = _ => throw unknown };
        Assert.AreSame(unknown, await Assert.ThrowsAsync<RepositoryFailureException>(() => failed.SignIn()));
        CollectionAssert.AreEqual(new[] { "password", "account", "audit" }, failed.Calls);
        using CancellationTokenSource cancellation = new();
        using LoginIssuer cancelled = new(issuer) { Audit = row => { cancellation.Cancel(); return [row]; } };
        await Assert.ThrowsAsync<OperationCanceledException>(() => cancelled.SignIn(token: cancellation.Token));
        CollectionAssert.AreEqual(new[] { "password", "account", "audit" }, cancelled.Calls);
    }

    [TestMethod]
    public async Task InteractiveAppLoginNoIPUsesExistingDispositionAndValidatesTheActualIssuedAssertion()
    {
        using var issuer = IsolatedIssuer();
        using LoginIssuer fixture = new(issuer);
        Assert.AreEqual(AppLoginCandidateOutcome.AssertionIssued, (await fixture.SignIn(ip: null)).Outcome);
        CollectionAssert.AreEqual(new[] { "password", "account", "issue" }, fixture.Calls);
        ITokenBuilder builder = issuer.GetRequiredService<ITokenBuilder>();
        using var other = IsolatedIssuer();
        foreach (Func<Task<string>> issue in new Func<Task<string>>[]
        {
            () => Task.FromResult("invalid"),
            () => builder.BuildAsync(App, Guid.NewGuid().ToKey(), audience: App.ToString("D")),
            () => builder.BuildAsync(OtherApp, Candidate.ToKey(), audience: App.ToString("D")),
            () => builder.BuildAsync(App, Candidate.ToKey(), audience: OtherApp.ToString("D")),
            () => other.GetRequiredService<ITokenBuilder>().BuildAsync(App, Candidate.ToKey(), audience: App.ToString("D")),
        })
        {
            fixture.Issue = issue;
            var result = await fixture.SignIn();
            Assert.AreEqual(AppLoginCandidateOutcome.Unavailable, result.Outcome);
            Assert.IsNull(result.Assertion);
        }
    }

    [TestMethod]
    public async Task InteractiveAppLoginNeverReleasesExpiredEmailProofAfterSlowSigning()
    {
        using var issuer = IsolatedIssuer();
        using LoginIssuer fixture = new(issuer);
        fixture.Email.Active();
        fixture.Issue = () =>
        {
            fixture.Email.Clock.Now = Start.AddMinutes(10);
            return issuer.GetRequiredService<ITokenBuilder>().BuildAsync(App, Candidate.ToKey(), audience: App.ToString("D"));
        };
        var result = await fixture.SignIn(EmailBody(true));
        Assert.AreEqual(AppLoginCandidateOutcome.Rejected, result.Outcome);
        Assert.IsNull(result.Assertion);
        CollectionAssert.AreEqual(new[] { "account", "audit", "issue" }, fixture.Calls);
    }

    [TestMethod]
    public Task InteractiveAppLoginRunsConfirmedFirstEmailAndReturningPasswordThroughSignedRepositories() =>
        Tables.WithTablesAsync(async tables =>
        {
            using var issuer = IsolatedIssuer();
            BoundLogin delivery = new(tables);
            var users = new CloudTableRepository<User>(tables.Factory.Object, NullLogger<CloudTableRepository<User>>.Instance)
                { TableName = tables.RawUser.Name };
            var logins = new CloudTableRepository<Login>(tables.Factory.Object, NullLogger<CloudTableRepository<Login>>.Instance)
                { TableName = tables.RawLogin.Name };
            Lazy<IRepository<User>> repository = new(() => users);
            using GenericDomainRepository<AuthenticationDomain, User> domains = new(
                () => new(repository, [], new(() => issuer.GetRequiredService<ITokenBuilder>())), repository);
            Mock<IConfigurationProvider> settings = new(MockBehavior.Strict);
            InteractiveAppLogin subject = new(new(new(() => logins), settings.Object), new(() => domains),
                issuer.GetRequiredService<PrincipalParser>());

            async Task<InteractiveAppLoginResult> Submit(string body)
            {
                using var json = JsonDocument.Parse(body);
                var lifecycle = TOTPLoginLifecycle.ForRepository(tables.Factory.Object, delivery.Policy, delivery.Channel,
                    delivery.Clock, CancellationToken.None);
                return await subject.AuthenticateAsync(App, json.RootElement, lifecycle, TestIP, default);
            }

            using var policy = WorkerPolicy(RandomNumberGenerator.GetBytes(32));
            CapturingNotificationBroker broker = new();
            TOTPLoginLifecycle Operation(CancellationToken token) => TOTPLoginLifecycle.ForRepository(tables.Factory.Object,
                policy, new DeliveredNotificationChannel(broker, delivery.Clock),
                delivery.Clock, token);

            using var connection = new CancellationTokenSource();
            var request = Post(EmailBody(false));
            request.HttpContext.RequestAborted = connection.Token;
            await Expect(subject, Operation, request, 202, "email");
            Assert.IsEmpty(await delivery.Users());
            Assert.IsNotNull(broker.Body);
            using var command = JsonDocument.Parse(broker.Body);
            string? code = command.RootElement.GetProperty("parameters").GetProperty("VerificationCode").GetString();
            Assert.IsTrue(code is { Length: 6 } && code.All(char.IsAsciiDigit));
            string verify = JsonSerializer.Serialize(new { logins = new[] {
                new { loginKind = "email", identity = Mailbox, credential = code } } });
            var success = await Expect(subject, Operation, Post(verify), 200);
            await Expect(subject, Operation, Post(null, success.Headers.Authorization.ToString()), 204);
            await Expect(subject, Operation, Post(verify), 401);
            Assert.AreEqual(1, broker.Calls);
            var first = (await delivery.Users()).Single();
            Assert.AreEqual(TestIP, first.GetString("LastIP"));
            Assert.IsFalse(first.ContainsKey(nameof(User.HasDisabledValue)));
            Guid linked = Guid.Parse(first.RowKey);
            Assert.AreEqual(linked, (await delivery.ReadLogin()).GetGuid("User"));

            var username = InventedPassword(settings.Object, Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)));
            username.User = linked;
            await logins.CreateAsync(username, replaceIfExist: false);
            var password = await Submit(UsernameBody());
            Assert.AreEqual(AppLoginCandidateOutcome.AssertionIssued, password.Outcome);
            Assert.IsFalse(string.IsNullOrWhiteSpace(password.Assertion));
            var returning = (await delivery.Users()).Single();
            Assert.AreNotEqual(first.ETag, returning.ETag);
            Assert.AreEqual(TestIP, returning.GetString("LastIP"));
            Assert.AreEqual(first.RowKey, returning.RowKey);
            Assert.AreEqual(AppLoginCheckOutcome.Confirmed, await subject.ValidateBearerAsync(App, password.Assertion, default));

            // An incomplete activation projection must not become implicitly enabled.
            returning.Remove("Disabled");
            await tables.RawUser.UpdateEntityAsync(returning, returning.ETag, TableUpdateMode.Replace);
            Assert.AreEqual(AppLoginCheckOutcome.Unknown, await subject.ValidateBearerAsync(App, password.Assertion, default));
            Assert.AreEqual(AppLoginCandidateOutcome.Unavailable, (await Submit(UsernameBody())).Outcome);
        });

    [TestMethod]
    public Task CapturedEmailUsesOneOrdinaryAddressAcrossTwoAppsWithoutSharingIdentity() =>
        Tables.WithTablesAsync(async tables =>
        {
            using var issuer = IsolatedIssuer();
            BoundLogin delivery = new(tables);
            var users = new CloudTableRepository<User>(tables.Factory.Object, NullLogger<CloudTableRepository<User>>.Instance)
                { TableName = tables.RawUser.Name };
            var logins = new CloudTableRepository<Login>(tables.Factory.Object, NullLogger<CloudTableRepository<Login>>.Instance)
                { TableName = tables.RawLogin.Name };
            Lazy<IRepository<User>> repository = new(() => users);
            using GenericDomainRepository<AuthenticationDomain, User> domains = new(
                () => new(repository, [], new(() => issuer.GetRequiredService<ITokenBuilder>())), repository);
            var settings = new Mock<IConfigurationProvider>(MockBehavior.Strict);
            InteractiveAppLogin subject = new(new(new(() => logins), settings.Object), new(() => domains),
                issuer.GetRequiredService<PrincipalParser>());
            using var policy = WorkerPolicy(RandomNumberGenerator.GetBytes(32), permits: 10);
            CapturingNotificationBroker broker = new();
            TOTPLoginLifecycle Operation(CancellationToken token) => TOTPLoginLifecycle.ForRepository(tables.Factory.Object,
                policy, new DeliveredNotificationChannel(broker, delivery.Clock), delivery.Clock, token);
            string AddressBody(string address, string? code = null) => code is null
                ? JsonSerializer.Serialize(new { logins = new[] { new { loginKind = "email", identity = address } } })
                : JsonSerializer.Serialize(new { logins = new[] { new { loginKind = "email", identity = address, credential = code } } });
            async Task<string> Journey(Guid app, Guid other, bool first)
            {
                await Expect(subject, Operation, Post(AddressBody(Original)), 202, "email", app);
                await Expect(subject, Operation, Post(AddressBody(Mailbox)), 429, application: app);
                Assert.IsNotNull(broker.Body);
                using var command = JsonDocument.Parse(broker.Body);
                string? code = command.RootElement.GetProperty("parameters").GetProperty("VerificationCode").GetString();
                Assert.IsTrue(code is { Length: 6 } && code.All(char.IsAsciiDigit));
                // Only the first journey has no previously established counterpart.
                if (first) await Expect(subject, Operation, Post(AddressBody(Mailbox, code)), 401, application: other);
                var success = await Expect(subject, Operation, Post(AddressBody(Mailbox, code)), 200, application: app);
                string assertion = success.Headers.Authorization.ToString();
                await Expect(subject, Operation, Post(null, assertion), 204, application: app);
                await Expect(subject, Operation, Post(null, assertion), 401, application: other);
                await Expect(subject, Operation, Post(AddressBody(Mailbox, code)), 401, application: app);
                return assertion;
            }
            await Journey(App, OtherApp, first: true);
            var a = (await tables.RawLogin.GetEntityAsync<TableEntity>(Key(App).Partition, Mailbox)).Value;
            await Journey(OtherApp, App, first: false);
            var b = (await tables.RawLogin.GetEntityAsync<TableEntity>(Key(OtherApp).Partition, Mailbox)).Value;
            Assert.AreNotEqual(a.GetGuid("User"), b.GetGuid("User"));
            await Journey(App, OtherApp, first: false);
            var returned = (await tables.RawLogin.GetEntityAsync<TableEntity>(Key(App).Partition, Mailbox)).Value;
            Assert.AreEqual(a.GetGuid("User"), returned.GetGuid("User"));
            Assert.HasCount(2, await delivery.Users());
            Assert.AreEqual(3, broker.Calls);
            List<TableEntity> rows = [];
            await foreach (var row in tables.RawLogin.QueryAsync<TableEntity>()) rows.Add(row);
            Assert.HasCount(2, rows);
            foreach (var row in rows)
            {
                Assert.AreEqual(Mailbox, row.RowKey);
                Assert.IsFalse(row.ContainsKey("TestEmailCode") || row.ContainsKey("Proof") || row.ContainsKey("Challenge"));
                Assert.AreEqual(0, row.GetInt32("AttemptsLeft"));
            }
        });

    [TestMethod]
    public void OrdinaryEmailNormalizationNeverCreatesOrAdoptsRetiredSyntheticKeys()
    {
        const string address = "abc-00000000000000000000000000000001@test.invalid";
        Assert.AreEqual(address, Login.NormalizeEmail(address));
        Assert.IsNull(Login.NormalizeEmail("synthetic|" + address));
        Assert.IsNull(Login.OriginalEmailRowKey(address, "synthetic|" + address));
        Assert.AreEqual("Example+tag@example.invalid", Login.NormalizeEmail("Example+tag@EXAMPLE.INVALID"));
        Assert.AreNotEqual(Login.NormalizeEmail("Example+one@example.invalid"), Login.NormalizeEmail("Example+two@example.invalid"));
        Assert.AreEqual("Example+tag@EXAMPLE.INVALID", Login.OriginalEmailRowKey("Example+tag@EXAMPLE.INVALID", "Example+tag@example.invalid"));
    }

}
