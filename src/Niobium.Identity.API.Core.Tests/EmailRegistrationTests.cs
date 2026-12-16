using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Azure.Data.Tables;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using Niobium.Database.StorageTable;
using Niobium.Identity.API.Server;
using Niobium.Notification;
using Niobium.Platform.Identity;

namespace Niobium.Identity.API.Core.Tests;

[TestClass]
public sealed class EmailRegistrationTests
{
    private const string Address = "person@example.invalid";
    private static IdentityAPIOptions Settings(params Guid[] apps) => new()
    {
        TenantID = Guid.NewGuid(), ApplicationID = Guid.NewGuid(),
        ProfileWorkloadClients = [new() { ClientId = Guid.NewGuid(), ProfileTenants = apps, CanRead = true }],
        EmailCodeKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)),
        SelfRegistrationLimitPerMinute = 100,
    };

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class Transport(bool test) : IEmailCodeSender
    {
        public bool InspectInTest => test;
        public int Sends { get; private set; }
        public string? LastCode { get; private set; }
        public bool Offline { get; set; }

        public Task SendAsync(Guid application, string mailbox, Guid challenge, string code, CancellationToken cancellationToken)
        {
            Assert.IsFalse(test, "No real or simulated email should be sent from TEST.");
            if (Offline) throw new IOException();
            Sends++;
            LastCode = code;
            NotifyCommand command = JsonSerializer.Deserialize<NotifyCommand>(
                NotificationEmailCodeSender.Build(application, mailbox, challenge, code).Body.ToString(), JsonSerializerOptions.Web)!;
            Assert.AreEqual(application, command.Tenant);
            Assert.AreEqual("EmailVerification", command.Channel);
            Assert.AreEqual(mailbox, command.Destination);
            Assert.AreEqual(code, command.Parameters["VerificationCode"].ToString());
            Assert.AreEqual($"identity-email-{challenge:N}", command.ID);
            return Task.CompletedTask;
        }
    }

    [TestMethod]
    public async Task Only_the_hosted_TEST_provider_supports_inspection_and_never_opens_a_sender()
    {
        foreach (string site in new[] { "niobiumidentity-func-test", "niobiumidentity-func-prod", "local", "" })
        {
            IConfiguration configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
                { ["WEBSITE_SITE_NAME"] = site, ["TEST_ENVIRONMENT"] = "test" }).Build();
            await using NotificationEmailCodeSender sender = new(configuration);
            Assert.AreEqual(site == "niobiumidentity-func-test", sender.InspectInTest);
            Assert.AreEqual(site == "niobiumidentity-func-prod" ? "niobiumnotify-sb-prod.servicebus.windows.net" : null,
                NotificationEmailCodeSender.NamespaceFor(site));
        }
    }

    [TestMethod]
    public async Task Anonymous_requests_never_accept_user_ids_or_override_delivery_and_never_echo_codes()
    {
        Guid app = Guid.NewGuid(), id = Guid.NewGuid();
        Mock<IEmailRegistration> service = new(MockBehavior.Strict);
        service.Setup(m => m.RequestAsync(app, Address, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new EmailChallengeResult(EmailChallengeStatus.Accepted, id));
        EmailChallenges endpoint = new(service.Object);
        async Task<IActionResult> Send(string payload, string query = "", string media = "application/json")
        {
            DefaultHttpContext context = new();
            context.Request.QueryString = new(query);
            context.Request.ContentType = media;
            context.Request.Body = new MemoryStream(Encoding.UTF8.GetBytes(payload));
            var result = await endpoint.RunAsync(context.Request, app, default);
            Assert.AreEqual("no-store", context.Response.Headers.CacheControl.ToString());
            return result;
        }
        const string body = """{"email":"person@example.invalid"}""";
        var result = (ObjectResult)await Send(body);
        Assert.AreEqual(202, result.StatusCode);
        Assert.AreEqual(JsonSerializer.Serialize(new { challengeId = id }), JsonSerializer.Serialize(result.Value));
        foreach (string bad in new[] { "{", "null", new string('x', 1025), body.Insert(1, "\"User\":\"chosen\","),
            body.Insert(1, "\"test\":true,"), body.Insert(1, "\"email\":\"duplicate\",") })
            Assert.AreEqual(400, ((IStatusCodeActionResult)await Send(bad)).StatusCode);
        Assert.IsInstanceOfType<BadRequestResult>(await Send(body, "?email=other"));
        Assert.IsInstanceOfType<BadRequestResult>(await Send(body, media: "text/plain"));
    }

    [TestMethod]
    public async Task All_registered_apps_support_signup_with_valid_address_dedicated_key_and_available_capacity()
    {
        Guid app = Guid.NewGuid();
        var options = Settings(app);
        Guid other = Guid.NewGuid();
        options.ProfileWorkloadClients = [options.ProfileWorkloadClients[0],
            new() { ClientId = Guid.NewGuid(), ProfileTenants = [app, other], CanWrite = true }];
        options.SelfRegistrationLimitPerMinute = 1;
        using EmailRegistrationPolicy policy = new(Options.Create(options));
        EmailRegistration service = new(new(() => throw new AssertFailedException()),
            new(() => throw new AssertFailedException()), new Transport(true), policy, new Clock());
        Assert.IsNotNull(policy.KeyFor(other));
        Assert.IsNotNull(policy.KeyFor(app));
        Assert.IsNull(policy.KeyFor(Guid.Empty));
        Assert.AreEqual(EmailChallengeStatus.Disabled, (await service.RequestAsync(Guid.NewGuid(), Address, default)).Status);
        foreach (string bad in new[] { "a", "a@b", "a|b@test.invalid", "person:other@test.invalid", "a/b@example.invalid",
            "A <a@test.invalid>", " bad@test.invalid", "bad@example.invalid\n", new string('a', 39) + "@test.invalid" })
            Assert.AreEqual(EmailChallengeStatus.Invalid, (await service.RequestAsync(app, bad, default)).Status);
        using var lease = policy.Acquire();
        Assert.AreEqual(EmailChallengeStatus.Limited, (await service.RequestAsync(app, Address, default)).Status);
        options.ProfileWorkloadClients[0].ProfileTenants = [app, app];
        Assert.IsNull(policy.KeyFor(app));
        options.ProfileWorkloadClients[0].ProfileTenants = [app, Guid.Empty];
        Assert.IsNull(policy.KeyFor(app));
        options.ProfileWorkloadClients[0].ProfileTenants = [app];
        foreach (var bad in new[] { null, "", "@Microsoft.KeyVault(SecretUri=...)", Convert.ToBase64String(new byte[32]) })
        {
            options.EmailCodeKey = bad;
            Assert.IsNull(policy.KeyFor(app));
        }
    }

    [TestMethod]
    public void Test_reader_ranges_cannot_match_normal_email_logins()
    {
        foreach (string prefix in new[] { "ivc-", "ivt-", "abc-" })
        {
            string name = prefix + Guid.NewGuid().ToString("N");
            string synthetic = name + "@test.invalid";
            Assert.AreEqual(synthetic, Login.NormalizeEmail(synthetic));
            Assert.AreEqual("synthetic|" + synthetic, Login.BuildEmailRowKey(synthetic, true));
            Assert.AreEqual(synthetic, Login.BuildEmailRowKey(synthetic, false));
            Assert.IsNull(Login.NormalizeEmail("synthetic|" + synthetic));
            Assert.IsNull(Login.OriginalEmailRowKey(name + "@TEST.INVALID", Login.BuildEmailRowKey(synthetic, true)));
            foreach (string ordinary in new[] { prefix + "name@example.org", name + "@example.org",
                prefix + "short@test.invalid", prefix + new string('g', 32) + "@test.invalid" })
            {
                Assert.AreEqual(ordinary, Login.NormalizeEmail(ordinary));
                Assert.AreEqual(ordinary, Login.BuildEmailRowKey(ordinary, true));
            }
        }
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public Task Existing_mixed_case_email_keys_keep_their_user_and_never_merge_accounts(bool inspect)
        => WithLoginTablesAsync(async (logins, users, loginTable, userTable) =>
        {
            const string original = "person@ExAmPlE.INVALID";
            Guid app = Guid.NewGuid(), previous = Guid.NewGuid();
            string partition = $"60|{app:D}";
            // A pre-registration Login has neither challenge nor registration fields.
            await loginTable.AddEntityAsync(new TableEntity(partition, original) { ["User"] = previous });
            await users.CreateAsync(new User { Prefix = User.BuildPartitionKey(previous), ID = previous });
            using EmailRegistrationPolicy policy = new(Options.Create(Settings(app)));
            Transport sender = new(inspect);
            EmailRegistration service = new(new(() => logins), new(() => users), sender, policy, new Clock());

            async Task VerifyExisting()
            {
                var issued = await service.RequestAsync(app, original, default);
                Assert.AreEqual(EmailChallengeStatus.Accepted, issued.Status);
                var stored = (await loginTable.GetEntityAsync<TableEntity>(partition, original)).Value;
                Assert.AreEqual(issued.Challenge, stored.GetGuid("Challenge"));
                Assert.AreEqual(previous, stored.GetGuid("User"));
                string code = inspect ? stored.GetString("TestEmailCode") : sender.LastCode!;
                Assert.IsNull(await service.VerifyAsync(app, Address, issued.Challenge, code, default));
                Assert.AreEqual(previous, await service.VerifyAsync(app, original, issued.Challenge, code, default));
                Assert.IsNull(await service.VerifyAsync(app, original, issued.Challenge, code, default));
            }

            await VerifyExisting();
            Assert.IsNull(await logins.RetrieveAsync(partition, Address));
            Assert.AreEqual(1, userTable.Query<TableEntity>().Count());

            // If both spellings already exist, the exact Login must still win.
            Guid other = Guid.NewGuid();
            await loginTable.AddEntityAsync(new TableEntity(partition, Address) { ["User"] = other });
            await users.CreateAsync(new User { Prefix = User.BuildPartitionKey(other), ID = other });
            await VerifyExisting();
            var untouched = (await loginTable.GetEntityAsync<TableEntity>(partition, Address)).Value;
            Assert.AreEqual(other, untouched.GetGuid("User"));
            Assert.IsFalse(untouched.ContainsKey("Challenge"));
            Assert.AreEqual(2, userTable.Query<TableEntity>().Count());
        });

    [TestMethod]
    public Task New_email_logins_use_one_normalized_key_and_resend_limit_across_domain_casing()
        => WithLoginTablesAsync(async (logins, users, loginTable, _) =>
        {
            Guid app = Guid.NewGuid();
            using EmailRegistrationPolicy policy = new(Options.Create(Settings(app)));
            EmailRegistration service = new(new(() => logins), new(() => users), new Transport(true), policy, new Clock());
            const string submitted = "person@EXAMPLE.INVALID";
            var issued = await service.RequestAsync(app, submitted, default);
            Assert.AreEqual(EmailChallengeStatus.Accepted, issued.Status);
            Assert.AreEqual(EmailChallengeStatus.Limited, (await service.RequestAsync(app, Address, default)).Status);
            TableEntity stored = loginTable.Query<TableEntity>().Single();
            Assert.AreEqual(Address, stored.RowKey);
            Assert.IsNotNull(await service.VerifyAsync(app, submitted, issued.Challenge, stored.GetString("TestEmailCode"), default));
        });

    [TestMethod]
    [DataRow(true, false)]
    [DataRow(false, false)]
    [DataRow(true, true)]
    public Task A_single_verified_challenge_creates_or_resumes_only_its_app_login(bool inspect, bool synthetic)
        => WithLoginTablesAsync(async (logins, users, _, userTable) =>
        {
            string email = synthetic ? $"ivt-{Guid.NewGuid():N}@test.invalid" : Address;
            string rowKey = synthetic ? "synthetic|" + email : email;
            Guid app = Guid.NewGuid(), other = Guid.NewGuid();
            using EmailRegistrationPolicy policy = new(Options.Create(Settings(app, other)));
            Transport sender = new(inspect);
            Clock clock = new();
            EmailRegistration service = new(new(() => logins), new(() => users), sender, policy, clock);
            async Task<Login> Get(Guid scope) => (await logins.RetrieveAsync(
                Login.BuildPartitionKey(AuthenticationKind.Email, scope.ToKey()), rowKey))!;
            async Task<(Guid Id, string Code)> Request(Guid scope, bool advance = true)
            {
                if (advance) clock.Now += TimeSpan.FromMinutes(1);
                EmailChallengeResult result = await service.RequestAsync(scope, email, default);
                Assert.AreEqual(EmailChallengeStatus.Accepted, result.Status);
                Login item = await Get(scope);
                Assert.AreEqual(result.Challenge, item.Challenge);
                string code = inspect ? item.TestEmailCode : sender.LastCode!;
                Assert.AreEqual(8, code.Length);
                Assert.IsTrue(code.All(Char.IsAsciiDigit));
                Assert.IsNull(item.Credentials);
                Assert.AreNotEqual(code, item.Proof);
                if (!inspect) Assert.AreEqual(String.Empty, item.TestEmailCode);
                return (result.Challenge, code);
            }
            var first = await Request(app);
            Login pending = await Get(app);
            Assert.AreEqual(rowKey, pending.RowKey);
            if (synthetic)
                Assert.IsNull(await logins.RetrieveAsync(pending.PartitionKey, email));
            Assert.IsTrue(pending.RegistrationPending);
            Assert.AreEqual(Guid.Empty, pending.User);
            bool anyUsers = userTable.Query<TableEntity>().Any();
            Assert.IsFalse(anyUsers);
            Assert.AreEqual(EmailChallengeStatus.Limited, (await service.RequestAsync(app, email, default)).Status);
            Assert.IsNull(await service.VerifyAsync(other, email, first.Id, first.Code, default));
            Assert.IsNull(await service.VerifyAsync(app, "someone@example.invalid", first.Id, first.Code, default));
            var superseding = await Request(app);
            Assert.IsNull(await service.VerifyAsync(app, email, first.Id, first.Code, default));
            string wrong = superseding.Code == "00000000" ? "11111111" : "00000000";
            for (int i = 0; i < 5; ++i)
                Assert.IsNull(await service.VerifyAsync(app, email, superseding.Id, wrong, default));
            Assert.IsNull(await service.VerifyAsync(app, email, superseding.Id, superseding.Code, default));
            Assert.AreEqual(String.Empty, (await Get(app)).TestEmailCode);
            var stale = await Request(app);
            clock.Now += TimeSpan.FromMinutes(10);
            Assert.IsNull(await service.VerifyAsync(app, email, stale.Id, stale.Code, default));
            var valid = await Request(app);
            Task<Guid?> Redeem() => service.VerifyAsync(app, email, valid.Id, valid.Code, default);
            var outcomes = await Task.WhenAll(Redeem(), Redeem());
            Guid user = outcomes.Single(result => result.HasValue)!.Value;
            Assert.AreNotEqual(Guid.Empty, user);
            Assert.IsNull(await Redeem());
            Login login = await Get(app);
            Assert.IsFalse(login.RegistrationPending);
            Assert.AreEqual(user, login.User);
            Assert.AreEqual(String.Empty, login.TestEmailCode);
            Assert.AreEqual(String.Empty, login.Proof);
            var account = await users.RetrieveAsync(User.BuildPartitionKey(user), User.BuildRowKey(user));
            Assert.IsNotNull(account);
            Assert.AreEqual(login.RegistrationID, account.RegistrationID);
            var another = await Request(other);
            Guid? second = await service.VerifyAsync(other, email, another.Id, another.Code, default);
            Assert.IsNotNull(second);
            Assert.AreNotEqual(user, second);
            // A verified retry can finish the final ETag update after an interrupted creation.
            login.RegistrationPending = true;
            await logins.UpdateAsync(login);
            var retry = await Request(app, advance: false);
            Assert.AreEqual(user, await service.VerifyAsync(app, email, retry.Id, retry.Code, default));
            clock.Now += TimeSpan.FromMinutes(1);
            Assert.AreEqual(EmailChallengeStatus.Limited, (await service.RequestAsync(app, email, default)).Status);
            clock.Now += TimeSpan.FromHours(1);
            var returning = await Request(app);
            Assert.AreEqual(user, await service.VerifyAsync(app, email, returning.Id, returning.Code, default));
            account.Disabled = true;
            await users.UpdateAsync(account);
            var disabled = await Request(app);
            Assert.IsNull(await service.VerifyAsync(app, email, disabled.Id, disabled.Code, default));
            if (inspect)
                Assert.AreEqual(0, sender.Sends);
            else
            {
                sender.Offline = true;
                clock.Now += TimeSpan.FromMinutes(1);
                Assert.AreEqual(EmailChallengeStatus.Unavailable, (await service.RequestAsync(app, email, default)).Status);
            }
        });

    [TestMethod]
    public Task Test_login_inspection_completes_real_email_handlers_for_two_apps_without_sending_mail()
        => WithLoginTablesAsync(async (logins, users, loginTable, userTable) =>
        {
            Guid first = Guid.NewGuid(), second = Guid.NewGuid();
            string mailbox = $"ivt-{Guid.NewGuid():N}@test.invalid";
            using EmailRegistrationPolicy policy = new(Options.Create(Settings(first, second)));
            Transport sender = new(test: true);
            EmailRegistration registration = new(new(() => logins), new(() => users), sender, policy, new Clock());
            EmailChallenges challenges = new(registration);

            // Exercise the framework's actual assertion builder and consumer validator with an ephemeral key.
            using RSA key = RSA.Create(2048);
            ServiceCollection services = new();
            services.AddIdentity(options =>
            {
                options.AccessTokenIssuer = options.IDTokenIssuer = "https://identity.example.invalid";
                options.AccessTokenAudience = "local";
                options.IDTokenPublicKey = key.ExportSubjectPublicKeyInfoPem();
                options.IDTokenPrivateKey = key.ExportPkcs8PrivateKeyPem();
            });
            using ServiceProvider provider = services.BuildServiceProvider();
            PrincipalParser parser = provider.GetRequiredService<PrincipalParser>();
            Mock<IDomainRepository<AuthenticationDomain, User>> domains = new(MockBehavior.Strict);
            domains.Setup(d => d.GetAsync(It.IsAny<string>(), It.IsAny<string>(), false, It.IsAny<CancellationToken?>()))
                .ReturnsAsync((string partition, string row, bool _, CancellationToken? _) =>
                {
                    AuthenticationDomain domain = new(new(() => users), [], new(() => provider.GetRequiredService<ITokenBuilder>()));
                    domain.Initialize(partition, row);
                    return domain;
                });
            Authenticate authenticate = new(new Authenticator(new(() => domains.Object),
                [new EmailLoginRequestHandler(registration),
                 new PasswordLoginRequestHandler(new(() => logins), new Mock<IConfigurationProvider>(MockBehavior.Strict).Object)]));

            async Task<Guid> SignIn(Guid app, Guid other, Guid previous)
            {
                DefaultHttpContext start = new();
                start.Request.Method = "POST";
                start.Request.ContentType = "application/json";
                using MemoryStream body = new(JsonSerializer.SerializeToUtf8Bytes(new { email = mailbox }));
                start.Request.Body = body;
                var accepted = (ObjectResult)await challenges.RunAsync(start.Request, app, default);
                Assert.AreEqual(StatusCodes.Status202Accepted, accepted.StatusCode);
                Assert.AreEqual("no-store", start.Response.Headers.CacheControl.ToString());
                JsonElement reply = JsonSerializer.SerializeToElement(accepted.Value);
                Assert.AreEqual(1, reply.EnumerateObject().Count());
                Guid challenge = reply.GetProperty("challengeId").GetGuid();

                // Derive physical keys independently, exactly as a scoped TEST reader does.
                string partition = $"60|{app:D}", row = "synthetic|" + mailbox;
                TableEntity pending = (await loginTable.GetEntityAsync<TableEntity>(partition, row)).Value;
                Assert.AreEqual(challenge, pending.GetGuid("Challenge"));
                Assert.AreEqual(previous, pending.GetGuid("User"));
                Assert.AreEqual(previous == Guid.Empty, pending.GetBoolean("RegistrationPending"));
                string? code = pending.GetString("TestEmailCode");
                Assert.IsTrue(code is { Length: 8 } && code.All(Char.IsAsciiDigit));

                DefaultHttpContext Request(Guid selected)
                {
                    DefaultHttpContext context = new();
                    context.Request.Method = "POST";
                    byte[] basic = Encoding.UTF8.GetBytes($"{selected:D}|{mailbox}:EMAIL:{challenge:N}:{code}");
                    context.Request.Headers.Authorization = "Basic " + Convert.ToBase64String(basic);
                    CryptographicOperations.ZeroMemory(basic);
                    return context;
                }

                async Task Denied(Guid selected)
                {
                    var context = Request(selected);
                    var error = await Assert.ThrowsAsync<ApplicationException>(() => authenticate.RunAsync(context.Request, default));
                    Assert.AreEqual(Niobium.InternalError.AuthenticationRequired, error.ErrorCode);
                    Assert.IsFalse(context.Response.Headers.ContainsKey("Authorization"));
                }

                await Denied(other);
                var login = Request(app);
                IActionResult result = await authenticate.RunAsync(login.Request, default);
                Assert.IsInstanceOfType<OkResult>(result);
                string bearer = login.Response.Headers.Authorization.Single()!;
                Assert.IsTrue(bearer.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase));
                string token = bearer["Bearer ".Length..];
                ClaimsPrincipal principal = await parser.ParseIdentityAssertionAsync(token, app.ToString("D"), default);
                Assert.IsTrue(principal.Identity?.IsAuthenticated == true);
                Guid user = Guid.Parse(principal.FindAll(ClaimTypes.Sid).Single().Value);
                Assert.AreNotEqual(Guid.Empty, user);
                Assert.AreEqual(app.ToString("D"), principal.FindAll(ClaimTypes.GroupSid).Single().Value);
                await Assert.ThrowsAsync<ApplicationException>(() => parser.ParseIdentityAssertionAsync(token, other.ToString("D"), default));
                await Denied(app);

                TableEntity consumed = (await loginTable.GetEntityAsync<TableEntity>(partition, row)).Value;
                Assert.AreEqual(user, consumed.GetGuid("User"));
                Assert.AreEqual(false, consumed.GetBoolean("RegistrationPending"));
                Assert.IsTrue(String.IsNullOrEmpty(consumed.GetString("TestEmailCode")));
                return user;
            }

            Guid a = await SignIn(first, second, Guid.Empty);
            Guid b = await SignIn(second, first, Guid.Empty);
            Assert.AreNotEqual(a, b);
            Guid returning = await SignIn(first, second, a);
            Assert.AreEqual(a, returning);
            Guid otherReturning = await SignIn(second, first, b);
            Assert.AreEqual(b, otherReturning);
            Assert.AreEqual(0, sender.Sends);
            int accounts = userTable.Query<TableEntity>().Count();
            Assert.AreEqual(2, accounts);
        });

    private static async Task WithLoginTablesAsync(
        Func<IRepository<Login>, IRepository<User>, TableClient, TableClient, Task> scenario)
    {
        if (Environment.GetEnvironmentVariable("IDENTITY_AZURITE") != "true")
            Assert.Inconclusive("Run with IDENTITY_AZURITE=true and Azurite on loopback.");
        TableServiceClient storage = new("UseDevelopmentStorage=true");
        string loginTable = $"SignUpLogin{Guid.NewGuid():N}", userTable = $"SignUpUser{Guid.NewGuid():N}";
        await storage.CreateTableAsync(loginTable);
        try
        {
            await storage.CreateTableAsync(userTable);
            Mock<IAzureTableClientFactory> factory = new(MockBehavior.Strict);
            foreach (string table in new[] { loginTable, userTable })
                factory.Setup(f => f.CreateClientAsync(It.IsAny<IEnumerable<DatabasePermissions>>(), table,
                    It.IsAny<string?>(), It.IsAny<CancellationToken>())).ReturnsAsync(storage);
            var logins = new CloudTableRepository<Login>(factory.Object, NullLogger<CloudTableRepository<Login>>.Instance)
                { TableName = loginTable };
            var users = new CloudTableRepository<User>(factory.Object, NullLogger<CloudTableRepository<User>>.Instance)
                { TableName = userTable };
            await scenario(logins, users, storage.GetTableClient(loginTable), storage.GetTableClient(userTable));
        }
        finally
        {
            await storage.DeleteTableAsync(loginTable);
            await storage.DeleteTableAsync(userTable);
        }
    }
}
