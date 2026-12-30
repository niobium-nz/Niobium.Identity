using System.Net;
using System.Security.Cryptography;
using System.Text;
using Azure;
using Azure.Core.Pipeline;
using Azure.Data.Tables;
using System.Text.Json;
using Niobium.Database.StorageTable;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using Niobium.Platform;
using Niobium.Platform.Functions;
using Niobium.Platform.Identity;

namespace Niobium.Identity.API.Core.Tests;

[TestClass]
public sealed class RepositoryFailureAdoptionTests
{
    private const string Address = "person@example.invalid";

    private sealed class Clock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
    }

    private sealed class EmailFixture : IDisposable
    {
        public Guid App { get; } = Guid.NewGuid();
        public Mock<IRepository<Login>> Logins { get; } = new(MockBehavior.Strict);
        public Mock<IRepository<User>> Users { get; } = new(MockBehavior.Strict);
        public Mock<IEmailCodeSender> Sender { get; } = new(MockBehavior.Strict);
        public DeliveredLoginProofPolicy Policy { get; } = new(Options.Create(new IdentityAPIOptions
        {
            EmailCodeKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)),
            SelfRegistrationLimitPerMinute = 100,
        }));
        public TimeProvider Time { get; } = new Clock();
        public string Partition => Login.BuildPartitionKey(AuthenticationKind.Email, App.ToKey());
        public EmailRegistration Service => new(new(() => Logins.Object), new(() => Users.Object),
            Sender.Object, new(false), Policy, Time);

        public Login Row(bool pending) => new()
        {
            PartitionKey = Partition, RowKey = Address, ETag = "fictional-version",
            User = Guid.NewGuid(), RegistrationID = Guid.NewGuid(), RegistrationPending = pending,
        };

        public void Read(Login? login)
            => Logins.Setup(r => r.RetrieveAsync(Partition, Address, null, It.IsAny<CancellationToken>()))
                .ReturnsAsync(login);

        public void NoSend() => Sender.VerifyNoOtherCalls();

        public void Dispose() => Policy.Dispose();
    }

    [TestMethod]
    [DataRow(RepositoryFailureKind.AccessDenied)]
    [DataRow(RepositoryFailureKind.Unavailable)]
    [DataRow(RepositoryFailureKind.Missing)]
    [DataRow(RepositoryFailureKind.Unknown)]
    [DataRow(RepositoryFailureKind.Cancelled)]
    public async Task Email_read_dependency_failure_is_not_absence_or_an_invalid_proof(RepositoryFailureKind kind)
    {
        using EmailFixture fixture = new();
        var failure = new RepositoryFailureException(kind, RepositoryWriteOutcome.NotApplicable);
        fixture.Logins.Setup(r => r.RetrieveAsync(fixture.Partition, Address, null, It.IsAny<CancellationToken>()))
            .ThrowsAsync(failure);

        Assert.AreSame(failure, await Assert.ThrowsAsync<RepositoryFailureException>(() =>
            fixture.Service.RequestAsync(fixture.App, Address, CancellationToken.None)));
        Assert.AreSame(failure, await Assert.ThrowsAsync<RepositoryFailureException>(() =>
            fixture.Service.VerifyAsync(fixture.App, Address, Guid.NewGuid(), "00000000", CancellationToken.None)));
        fixture.Logins.Verify(r => r.RetrieveAsync(fixture.Partition, Address, null, It.IsAny<CancellationToken>()), Times.Exactly(2));
        fixture.Logins.VerifyNoOtherCalls();
        fixture.Users.VerifyNoOtherCalls();
        fixture.NoSend();
    }

    [TestMethod]
    [DataRow(true, RepositoryFailureKind.AlreadyExists, RepositoryWriteOutcome.NotCommitted, true)]
    [DataRow(true, RepositoryFailureKind.AlreadyExists, RepositoryWriteOutcome.PossiblyCommitted, false)]
    [DataRow(true, RepositoryFailureKind.Conflict, RepositoryWriteOutcome.NotCommitted, false)]
    [DataRow(false, RepositoryFailureKind.StaleVersion, RepositoryWriteOutcome.NotCommitted, true)]
    [DataRow(false, RepositoryFailureKind.StaleVersion, RepositoryWriteOutcome.PossiblyCommitted, false)]
    [DataRow(false, RepositoryFailureKind.AccessDenied, RepositoryWriteOutcome.NotCommitted, false)]
    public async Task Email_send_arbitrates_only_the_proven_rejection_of_the_attempted_write(
        bool create, RepositoryFailureKind kind, RepositoryWriteOutcome outcome, bool limited)
    {
        using EmailFixture fixture = new();
        fixture.Read(create ? null : fixture.Row(pending: false));
        var failure = new RepositoryFailureException(kind, outcome);
        if (create)
            fixture.Logins.Setup(r => r.CreateAsync(It.IsAny<IEnumerable<Login>>(), false, null, It.IsAny<CancellationToken>()))
                .ThrowsAsync(failure);
        else
            fixture.Logins.Setup(r => r.UpdateAsync(It.IsAny<IEnumerable<Login>>(), true, true, It.IsAny<CancellationToken>()))
                .ThrowsAsync(failure);

        if (limited)
            Assert.AreEqual(EmailChallengeStatus.Limited,
                (await fixture.Service.RequestAsync(fixture.App, Address, CancellationToken.None)).Status);
        else
            Assert.AreSame(failure, await Assert.ThrowsAsync<RepositoryFailureException>(() =>
                fixture.Service.RequestAsync(fixture.App, Address, CancellationToken.None)));

        fixture.Logins.Verify(r => r.RetrieveAsync(fixture.Partition, Address, null, It.IsAny<CancellationToken>()), Times.Once);
        if (create)
            fixture.Logins.Verify(r => r.CreateAsync(It.IsAny<IEnumerable<Login>>(), false, null, It.IsAny<CancellationToken>()), Times.Once);
        else
            fixture.Logins.Verify(r => r.UpdateAsync(It.IsAny<IEnumerable<Login>>(), true, true, It.IsAny<CancellationToken>()), Times.Once);
        fixture.Logins.VerifyNoOtherCalls();
        fixture.Users.VerifyNoOtherCalls();
        fixture.NoSend();
    }

    [TestMethod]
    [DataRow(RepositoryFailureKind.StaleVersion, RepositoryWriteOutcome.NotCommitted, true)]
    [DataRow(RepositoryFailureKind.StaleVersion, RepositoryWriteOutcome.PossiblyCommitted, false)]
    [DataRow(RepositoryFailureKind.Unavailable, RepositoryWriteOutcome.PossiblyCommitted, false)]
    [DataRow(RepositoryFailureKind.Cancelled, RepositoryWriteOutcome.PossiblyCommitted, false)]
    public async Task Email_consume_rejection_or_uncertain_write_never_reaches_user_resolution(
        RepositoryFailureKind kind, RepositoryWriteOutcome outcome, bool lostRace)
    {
        using EmailFixture fixture = new();
        Login login = fixture.Row(pending: true);
        string code = login.Issue(fixture.Policy.KeyFor(fixture.App)!, fixture.Time.GetUtcNow(), false)!;
        fixture.Read(login);
        var failure = new RepositoryFailureException(kind, outcome);
        fixture.Logins.Setup(r => r.UpdateAsync(It.IsAny<IEnumerable<Login>>(), true, true, It.IsAny<CancellationToken>()))
            .ThrowsAsync(failure);

        if (lostRace)
            Assert.IsNull(await fixture.Service.VerifyAsync(fixture.App, Address, login.Challenge, code, CancellationToken.None));
        else
            Assert.AreSame(failure, await Assert.ThrowsAsync<RepositoryFailureException>(() =>
                fixture.Service.VerifyAsync(fixture.App, Address, login.Challenge, code, CancellationToken.None)));

        fixture.Logins.Verify(r => r.RetrieveAsync(fixture.Partition, Address, null, It.IsAny<CancellationToken>()), Times.Once);
        fixture.Logins.Verify(r => r.UpdateAsync(It.IsAny<IEnumerable<Login>>(), true, true, It.IsAny<CancellationToken>()), Times.Once);
        fixture.Logins.VerifyNoOtherCalls();
        fixture.Users.VerifyNoOtherCalls();
        fixture.NoSend();
    }

    [TestMethod]
    [DataRow(RepositoryWriteOutcome.NotCommitted, true, true)]
    [DataRow(RepositoryWriteOutcome.NotCommitted, true, false)]
    [DataRow(RepositoryWriteOutcome.PossiblyCommitted, false, false)]
    public async Task Email_legacy_pending_user_recovery_requires_confirmed_rejection_and_exact_marker(
        RepositoryWriteOutcome outcome, bool mayReadBack, bool matchingRegistration)
    {
        using EmailFixture fixture = new();
        Login login = fixture.Row(pending: true);
        string code = login.Issue(fixture.Policy.KeyFor(fixture.App)!, fixture.Time.GetUtcNow(), false)!;
        // Explicit readback returns the same persisted identity and issuance after the
        // successful consumption write; this is not another attempted proof.
        int reads = 0, writes = 0;
        fixture.Logins.Setup(r => r.RetrieveAsync(fixture.Partition, Address, null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => ++reads == 1 ? login : new Login
            {
                PartitionKey = login.PartitionKey, RowKey = login.RowKey, ETag = "readback-version",
                User = login.User, RegistrationID = login.RegistrationID, RegistrationPending = true,
                Challenge = login.Challenge, EmailChallengeConsumed = true, AttemptsLeft = 0,
            });
        fixture.Logins.Setup(r => r.UpdateAsync(It.IsAny<IEnumerable<Login>>(), true, true, It.IsAny<CancellationToken>()))
            .ReturnsAsync((IEnumerable<Login> rows, bool _, bool __, CancellationToken ___) =>
            {
                writes++;
                return rows;
            });
        var failure = new RepositoryFailureException(RepositoryFailureKind.AlreadyExists, outcome);
        fixture.Users.Setup(r => r.CreateAsync(It.IsAny<IEnumerable<User>>(), false, null, It.IsAny<CancellationToken>()))
            .ThrowsAsync(failure);
        if (mayReadBack)
        {
            fixture.Users.Setup(r => r.RetrieveAsync(User.BuildPartitionKey(login.User), User.BuildRowKey(login.User),
                null, It.IsAny<CancellationToken>()))
                .ReturnsAsync(new User { Prefix = User.BuildPartitionKey(login.User), ID = login.User,
                    RegistrationID = matchingRegistration ? login.RegistrationID : Guid.NewGuid() });
            Guid? resolved = await fixture.Service.VerifyAsync(fixture.App, Address, login.Challenge, code, CancellationToken.None);
            if (matchingRegistration) Assert.AreEqual(login.User, resolved);
            else Assert.IsNull(resolved);
            fixture.Users.Verify(r => r.RetrieveAsync(User.BuildPartitionKey(login.User), User.BuildRowKey(login.User),
                null, It.IsAny<CancellationToken>()), Times.Once);
            Assert.AreEqual(matchingRegistration ? 2 : 1, writes);
        }
        else
        {
            Assert.AreSame(failure, await Assert.ThrowsAsync<RepositoryFailureException>(() =>
                fixture.Service.VerifyAsync(fixture.App, Address, login.Challenge, code, CancellationToken.None)));
            Assert.AreEqual(1, writes);
        }
        Assert.AreEqual(2, reads);
        fixture.Users.Verify(r => r.CreateAsync(It.IsAny<IEnumerable<User>>(), false, null, It.IsAny<CancellationToken>()), Times.Once);
        fixture.Users.VerifyNoOtherCalls();
        fixture.NoSend();
    }

    [TestMethod]
    [DataRow(RepositoryWriteOutcome.NotCommitted, true)]
    [DataRow(RepositoryWriteOutcome.PossiblyCommitted, false)]
    public async Task Email_final_link_stale_or_uncertain_write_never_returns_a_user(
        RepositoryWriteOutcome outcome, bool lostRace)
    {
        using EmailFixture fixture = new();
        Login login = fixture.Row(pending: true);
        string code = login.Issue(fixture.Policy.KeyFor(fixture.App)!, fixture.Time.GetUtcNow(), false)!;
        int reads = 0, writes = 0;
        fixture.Logins.Setup(r => r.RetrieveAsync(fixture.Partition, Address, null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => ++reads == 1 ? login : new Login
            {
                PartitionKey = login.PartitionKey, RowKey = login.RowKey, ETag = "readback-version",
                User = login.User, RegistrationID = login.RegistrationID, RegistrationPending = true,
                Challenge = login.Challenge, EmailChallengeConsumed = true, AttemptsLeft = 0,
            });
        var failure = new RepositoryFailureException(RepositoryFailureKind.StaleVersion, outcome);
        fixture.Logins.Setup(r => r.UpdateAsync(It.IsAny<IEnumerable<Login>>(), true, true, It.IsAny<CancellationToken>()))
            .Returns((IEnumerable<Login> rows, bool _, bool __, CancellationToken ___) =>
                ++writes == 1 ? Task.FromResult(rows) : Task.FromException<IEnumerable<Login>>(failure));
        fixture.Users.Setup(r => r.CreateAsync(It.IsAny<IEnumerable<User>>(), false, null, It.IsAny<CancellationToken>()))
            .ReturnsAsync((IEnumerable<User> rows, bool _, DateTimeOffset? __, CancellationToken ___) => rows);
        fixture.Users.Setup(r => r.RetrieveAsync(User.BuildPartitionKey(login.User), User.BuildRowKey(login.User),
            null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new User { Prefix = User.BuildPartitionKey(login.User), ID = login.User, RegistrationID = login.RegistrationID });

        if (lostRace)
            Assert.IsNull(await fixture.Service.VerifyAsync(fixture.App, Address, login.Challenge, code, CancellationToken.None));
        else
            Assert.AreSame(failure, await Assert.ThrowsAsync<RepositoryFailureException>(() =>
                fixture.Service.VerifyAsync(fixture.App, Address, login.Challenge, code, CancellationToken.None)));
        Assert.AreEqual(2, reads);
        Assert.AreEqual(2, writes);
        fixture.Users.Verify(r => r.CreateAsync(It.IsAny<IEnumerable<User>>(), false, null, It.IsAny<CancellationToken>()), Times.Once);
        fixture.Users.Verify(r => r.RetrieveAsync(User.BuildPartitionKey(login.User), User.BuildRowKey(login.User),
            null, It.IsAny<CancellationToken>()), Times.Once);
        fixture.Users.VerifyNoOtherCalls();
        fixture.NoSend();
    }

    [TestMethod]
    [DataRow(RepositoryFailureKind.AccessDenied)]
    [DataRow(RepositoryFailureKind.Unavailable)]
    public async Task Password_read_dependency_failure_never_becomes_invalid_credentials(RepositoryFailureKind kind)
    {
        Mock<IRepository<Login>> logins = new(MockBehavior.Strict);
        Mock<IConfigurationProvider> configuration = new(MockBehavior.Strict);
        configuration.Setup(c => c.GetSettingAsStringAsync(PasswordLoginRequestHandler.SETTING_PASSWORD_HASH_KEY, It.IsAny<bool>()))
            .ReturnsAsync("fictional-password-test-setting");
        var failure = new RepositoryFailureException(kind, RepositoryWriteOutcome.NotApplicable);
        logins.Setup(r => r.RetrieveAsync(It.IsAny<string>(), It.IsAny<string>(), null, It.IsAny<CancellationToken>()))
            .ThrowsAsync(failure);
        PasswordLoginRequestHandler handler = new(new(() => logins.Object), configuration.Object);
        Assert.AreSame(failure, await Assert.ThrowsAsync<RepositoryFailureException>(() =>
            handler.HandleAsync(AuthenticationScheme.BasicLoginScheme, $"{Guid.NewGuid():D}|fixture-user",
                $"{PasswordLoginRequestHandler.PASSWORD_LOGIN_CREDENTIAL_PREFIX}fixture", null)));
    }

    [TestMethod]
    [DataRow(true, false)]
    [DataRow(false, false)]
    [DataRow(false, true)]
    public async Task Audit_outcome_must_complete_before_assertion_response(bool uncertain, bool cancelAfterAudit)
    {
        Guid application = Guid.NewGuid(), userId = Guid.NewGuid();
        string partition = User.BuildPartitionKey(userId), row = User.BuildRowKey(userId);
        using CancellationTokenSource source = new();
        CancellationToken token = source.Token;
        var failure = new RepositoryFailureException(RepositoryFailureKind.Unavailable, RepositoryWriteOutcome.PossiblyCommitted);
        Mock<IRepository<User>> users = new(MockBehavior.Strict);
        users.Setup(r => r.RetrieveAsync(partition, row, null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => new User { Prefix = partition, ID = userId, ETag = "fictional-version" });
        DefaultHttpContext context = new();
        users.Setup(r => r.UpdateAsync(It.IsAny<IEnumerable<User>>(), true, false, token))
            .Returns((IEnumerable<User> rows, bool _, bool __, CancellationToken ___) =>
            {
                Assert.IsFalse(context.Response.Headers.ContainsKey("Authorization"));
                if (cancelAfterAudit) source.Cancel();
                return uncertain ? Task.FromException<IEnumerable<User>>(failure) : Task.FromResult(rows);
            });
        Mock<ITokenBuilder> builder = new(MockBehavior.Strict);
        builder.Setup(b => b.BuildAsync(application, userId.ToKey(), null, application.ToString(), null))
            .ReturnsAsync("fixture-assertion-only");
        Mock<IDomainRepository<AuthenticationDomain, User>> domains = new(MockBehavior.Strict);
        domains.Setup(d => d.GetAsync(partition, row, false, It.IsAny<CancellationToken?>()))
            .ReturnsAsync(() =>
            {
                AuthenticationDomain domain = new(new(() => users.Object), [], new(() => builder.Object));
                domain.Initialize(partition, row);
                return domain;
            });
        Mock<ILoginRequestHandler> handler = new(MockBehavior.Strict);
        handler.Setup(h => h.CanHandle(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string?>())).Returns(true);
        handler.Setup(h => h.HandleAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<string?>()))
            .ReturnsAsync(new LoginResult { App = application, User = userId });
        Authenticator authenticator = new(new(() => domains.Object), [handler.Object]);
        context.Request.Headers.Authorization = "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes("fixture:invented"));
        context.Request.Headers["CF-Connecting-IP"] = "192.0.2.1";

        if (uncertain)
        {
            Assert.AreSame(failure, await Assert.ThrowsAsync<RepositoryFailureException>(() =>
                authenticator.AuthenticateAsync(context.Request, token)));
            Assert.IsFalse(context.Response.Headers.ContainsKey("Authorization"));
        }
        else if (cancelAfterAudit)
        {
            await Assert.ThrowsAsync<OperationCanceledException>(() =>
                authenticator.AuthenticateAsync(context.Request, token));
            Assert.IsFalse(context.Response.Headers.ContainsKey("Authorization"));
        }
        else
        {
            Assert.IsInstanceOfType<OkResult>(await authenticator.AuthenticateAsync(context.Request, token));
            Assert.IsTrue(context.Response.Headers.ContainsKey("Authorization"));
        }
        users.Verify(r => r.RetrieveAsync(partition, row, null, token), Times.Exactly(2));
        users.Verify(r => r.UpdateAsync(It.IsAny<IEnumerable<User>>(), true, false, token), Times.Once);
        domains.Verify(d => d.GetAsync(partition, row, false, token), Times.Exactly(2));
    }

    [TestMethod]
    public async Task Profile_inherits_strict_point_read_and_preserves_keys_and_ETag()
    {
        Guid app = Guid.NewGuid(), user = Guid.NewGuid();
        int requests = 0;
        using TypedProfileStorageFixture fixture = new((request, _) =>
        {
            Assert.AreEqual(HttpMethod.Get, request.Method);
            requests++;
            return Task.FromResult(requests switch
            {
                1 => TypedProfileStorageFixture.Row(app, user),
                2 => TypedProfileStorageFixture.Error(HttpStatusCode.NotFound, "EntityNotFound"),
                3 => TypedProfileStorageFixture.Error(HttpStatusCode.NotFound, "TableNotFound"),
                _ => throw new InvalidOperationException("Unexpected fictional request"),
            });
        });
        var found = await fixture.Repository.RetrieveAsync(app.ToString("D"), user.ToString("D"));
        Assert.IsNotNull(found);
        Assert.AreEqual("fictional-value", found["Name"]);
        Assert.AreEqual(app.ToString("D"), found["PartitionKey"]);
        Assert.AreEqual(user.ToString("D"), found["RowKey"]);
        Assert.AreEqual("W/\"fixture\"", found[Database.StorageTable.Constants.AzureTableETagKey]);
        Assert.IsNull(await fixture.Repository.RetrieveAsync(app.ToString("D"), user.ToString("D")));
        var failure = await Assert.ThrowsAsync<RepositoryFailureException>(() =>
            fixture.Repository.RetrieveAsync(app.ToString("D"), user.ToString("D")));
        Assert.AreEqual(RepositoryFailureKind.Unavailable, failure.Kind);
        Assert.AreEqual(RepositoryWriteOutcome.NotApplicable, failure.WriteOutcome);
        fixture.Factory.Verify(f => f.CreateClientAsync(
            It.Is<IEnumerable<DatabasePermissions>>(p => p.SequenceEqual(new[] { DatabasePermissions.Query })),
            TypedProfileStorageFixture.Table, app.ToString("D"), It.IsAny<CancellationToken>()), Times.Exactly(3));
        Assert.AreEqual(3, requests);
    }

    [TestMethod]
    [DataRow(true, true, HttpStatusCode.Conflict, "EntityAlreadyExists", RepositoryFailureKind.AlreadyExists)]
    [DataRow(true, false, HttpStatusCode.Conflict, "EntityAlreadyExists", RepositoryFailureKind.AlreadyExists)]
    [DataRow(true, true, HttpStatusCode.Conflict, "OtherConflict", RepositoryFailureKind.Conflict)]
    [DataRow(false, true, HttpStatusCode.PreconditionFailed, "UpdateConditionNotSatisfied", RepositoryFailureKind.StaleVersion)]
    [DataRow(false, false, HttpStatusCode.PreconditionFailed, "UpdateConditionNotSatisfied", RepositoryFailureKind.StaleVersion)]
    [DataRow(false, true, HttpStatusCode.NotFound, "TableNotFound", RepositoryFailureKind.Missing)]
    public async Task Signed_profile_adapter_preserves_exact_write_outcome_and_condition(
        bool create, bool singleAttempt, HttpStatusCode status, string code, RepositoryFailureKind kind)
    {
        int writes = 0;
        using TypedProfileStorageFixture fixture = new((request, _) =>
        {
            writes++;
            if (create) Assert.AreEqual(HttpMethod.Post, request.Method);
            else Assert.AreEqual("W/\"fixture\"", request.Headers.GetValues("If-Match").Single());
            return Task.FromResult(TypedProfileStorageFixture.Error(status, code));
        }, singleAttempt);
        var row = new Dictionary<string, object>
        {
            ["PartitionKey"] = Guid.NewGuid().ToString("D"), ["RowKey"] = Guid.NewGuid().ToString("D"),
            ["Name"] = "fictional-value",
        };
        if (!create) row["ETag"] = "W/\"fixture\"";
        var failure = await Assert.ThrowsAsync<RepositoryFailureException>(() => create
            ? fixture.Repository.CreateAsync([row], replaceIfExist: false)
            : fixture.Repository.UpdateAsync([row], preconditionCheck: true, mergeIfExists: true));
        Assert.AreEqual(kind, failure.Kind);
        Assert.AreEqual(singleAttempt ? RepositoryWriteOutcome.NotCommitted : RepositoryWriteOutcome.PossiblyCommitted,
            failure.WriteOutcome);
        Assert.AreEqual(1, writes);
    }

    [TestMethod]
    public async Task Profile_inherited_read_confirms_ambiguous_absence_on_the_same_partition()
    {
        string app = Guid.NewGuid().ToString("D"), user = Guid.NewGuid().ToString("D");
        int requests = 0;
        using TypedProfileStorageFixture fixture = new((request, _) =>
        {
            Assert.AreEqual(HttpMethod.Get, request.Method);
            if (++requests == 1)
            {
                StringAssert.Contains(WebUtility.UrlDecode(request.RequestUri!.AbsolutePath), $"PartitionKey='{app}',RowKey='{user}'");
                return Task.FromResult(TypedProfileStorageFixture.Error(HttpStatusCode.NotFound, "ResourceNotFound"));
            }
            string query = WebUtility.UrlDecode(request.RequestUri!.Query);
            StringAssert.Contains(query, $"PartitionKey eq '{app}'");
            StringAssert.Contains(query, $"RowKey eq '{user}'");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"value":[]}""", Encoding.UTF8, "application/json"),
            });
        });
        Assert.IsNull(await fixture.Repository.RetrieveAsync(app, user));
        fixture.Factory.Verify(f => f.CreateClientAsync(It.IsAny<IEnumerable<DatabasePermissions>>(),
            TypedProfileStorageFixture.Table, app, It.IsAny<CancellationToken>()), Times.Once);
        Assert.AreEqual(2, requests);
    }

    [TestMethod]
    public async Task Profile_typed_point_read_propagates_caller_cancellation()
    {
        using CancellationTokenSource source = new();
        int requests = 0;
        using TypedProfileStorageFixture fixture = new((_, token) =>
        {
            requests++;
            source.Cancel();
            return Task.FromCanceled<HttpResponseMessage>(source.Token);
        });
        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            fixture.Repository.RetrieveAsync(Guid.NewGuid().ToString("D"), Guid.NewGuid().ToString("D"), cancellationToken: source.Token));
        Assert.AreEqual(1, requests);
    }

    [TestMethod]
    public async Task Actual_shared_functions_adaptor_sanitizes_typed_http_failure_and_passes_non_http()
    {
        ServiceCollection services = new();
        services.AddSingleton(new ErrorHandlingMiddleware(NullLogger<ErrorHandlingMiddleware>.Instance));
        using ServiceProvider provider = services.BuildServiceProvider();
        FunctionMiddlewareAdaptor<ErrorHandlingMiddleware> adaptor = new(provider);
        var failure = new RepositoryFailureException(RepositoryFailureKind.AccessDenied, RepositoryWriteOutcome.PossiblyCommitted,
            new InvalidOperationException("fictional-native-detail"));

        DefaultHttpContext http = new();
        using MemoryStream body = new();
        http.Response.Body = body;
        Mock<FunctionContext> context = new(MockBehavior.Strict);
        context.SetupGet(c => c.Items).Returns(new Dictionary<object, object> { ["HttpRequestContext"] = http });
        await adaptor.Invoke(context.Object, _ =>
        {
            http.Response.Headers.Authorization = "fixture-prepared-header";
            return Task.FromException(failure);
        });
        Assert.AreEqual(StatusCodes.Status503ServiceUnavailable, http.Response.StatusCode);
        Assert.IsFalse(http.Response.Headers.ContainsKey("Authorization"));
        string payload = Encoding.UTF8.GetString(body.ToArray());
        StringAssert.Contains(payload, "The service is temporarily unavailable.");
        Assert.IsFalse(payload.Contains("fictional-native-detail", StringComparison.Ordinal));
        Assert.IsFalse(payload.Contains("fixture-prepared-header", StringComparison.Ordinal));

        Mock<FunctionContext> noHttp = new(MockBehavior.Strict);
        noHttp.SetupGet(c => c.Items).Returns(new Dictionary<object, object>());
        Assert.AreSame(failure, await Assert.ThrowsAsync<RepositoryFailureException>(() =>
            adaptor.Invoke(noHttp.Object, _ => Task.FromException(failure))));
    }

    [TestMethod]
    public async Task Actual_shared_functions_adaptor_preserves_cancellation_and_started_response()
    {
        ServiceCollection services = new();
        services.AddSingleton(new ErrorHandlingMiddleware(NullLogger<ErrorHandlingMiddleware>.Instance));
        using ServiceProvider provider = services.BuildServiceProvider();
        FunctionMiddlewareAdaptor<ErrorHandlingMiddleware> adaptor = new(provider);
        var failure = new RepositoryFailureException(RepositoryFailureKind.Unavailable, RepositoryWriteOutcome.PossiblyCommitted,
            new InvalidOperationException("fictional-native-detail"));
        using CancellationTokenSource source = new();
        source.Cancel();
        DefaultHttpContext cancelled = new() { RequestAborted = source.Token };
        using MemoryStream body = new();
        cancelled.Response.Body = body;
        Mock<FunctionContext> context = new(MockBehavior.Strict);
        context.SetupGet(c => c.Items).Returns(new Dictionary<object, object> { ["HttpRequestContext"] = cancelled });
        RepositoryFailureException observed = await Assert.ThrowsAsync<RepositoryFailureException>(() =>
            adaptor.Invoke(context.Object, _ => Task.FromException(failure)));
        Assert.AreEqual(failure.Kind, observed.Kind);
        Assert.AreEqual(failure.WriteOutcome, observed.WriteOutcome);
        Assert.IsNull(observed.InnerException);
        Assert.AreEqual(0L, body.Length);

        DefaultHttpContext started = new();
        started.Features.Set<IHttpResponseFeature>(new StartedResponseFeature { StatusCode = 202 });
        context.SetupGet(c => c.Items).Returns(new Dictionary<object, object> { ["HttpRequestContext"] = started });
        observed = await Assert.ThrowsAsync<RepositoryFailureException>(() =>
            adaptor.Invoke(context.Object, _ => Task.FromException(failure)));
        Assert.AreEqual(failure.Kind, observed.Kind);
        Assert.AreEqual(failure.WriteOutcome, observed.WriteOutcome);
        Assert.IsNull(observed.InnerException);
        Assert.AreEqual(202, started.Response.StatusCode);
    }

    private sealed class StartedResponseFeature : HttpResponseFeature
    {
        public override bool HasStarted => true;
    }
}


/// <summary>Actual signed StorageTable repository and SDK with an in-memory transport.</summary>
internal sealed class TypedProfileStorageFixture : IDisposable
{
    public const string Table = "FictionalProfiles";
    public Mock<IAzureTableClientFactory> Factory { get; } = new(MockBehavior.Strict);
    public ProfileRepository Repository { get; }
    private readonly HttpClient http;

    public TypedProfileStorageFixture(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send,
        bool singleAttempt = true)
    {
        http = new(new Handler((request, token) =>
        {
            if (request.RequestUri is not { Host: "fixture.table.core.windows.net" })
                throw new InvalidOperationException("Unexpected fictional transport origin.");
            return send(request, token);
        }));
        TableClientOptions options = new() { Transport = new HttpClientTransport(http) };
        options.Retry.MaxRetries = 0;
        var client = new TableServiceClient(new Uri("https://fixture.table.core.windows.net"),
            new AzureSasCredential("sv=2022-11-02&sig=fixture"), options);
        Factory.SetupGet(f => f.ReportSemanticFailures).Returns(true);
        Factory.SetupGet(f => f.GuaranteesSingleAttemptWrites).Returns(singleAttempt);
        Factory.Setup(f => f.CreateClientAsync(It.IsAny<IEnumerable<DatabasePermissions>>(),
            Table, It.IsAny<string?>(), It.IsAny<CancellationToken>())).ReturnsAsync(client);
        Repository = new(Factory.Object, NullLogger<CloudTableRepository<Dictionary<string, object>>>.Instance)
        {
            TableName = Table,
        };
    }

    public static HttpResponseMessage Row(Guid app, Guid user) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(JsonSerializer.Serialize(new Dictionary<string, string>
        {
            ["odata.etag"] = "W/\"fixture\"",
            ["PartitionKey"] = app.ToString("D"), ["RowKey"] = user.ToString("D"), ["Name"] = "fictional-value",
        }), Encoding.UTF8, "application/json"),
    };

    public static HttpResponseMessage Error(HttpStatusCode status, string code)
    {
        HttpResponseMessage response = new(status)
        {
            Content = new StringContent(JsonSerializer.Serialize(new Dictionary<string, object>
            {
                ["odata.error"] = new { code, message = new { lang = "en-US", value = "fictional failure" } },
            }), Encoding.UTF8, "application/json"),
        };
        response.Headers.Add("x-ms-error-code", code);
        return response;
    }

    private sealed class Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
            => send(request, token);
    }

    public void Dispose() => http.Dispose();
}
