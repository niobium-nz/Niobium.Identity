using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Niobium.Platform;

namespace Niobium.Identity.API.Core.Tests;

public sealed partial class TOTPLoginLifecycleTests
{
    private static HttpRequest Post(string? json = null, string? authorization = null)
    {
        HttpRequest request = new DefaultHttpContext().Request;
        request.Method = HttpMethods.Post;
        request.Headers["CF-Connecting-IP"] = TestIP;
        if (authorization is not null)
            request.Headers.Authorization = authorization;
        if (json is not null)
        {
            request.ContentType = "application/json; charset=utf-8";
            request.Body = new MemoryStream(Encoding.UTF8.GetBytes(json));
        }
        return request;
    }

    private static Task<HttpResponse> Expect(LoginIssuer fixture, HttpRequest request, int status,
        string? prompt = null, Guid? application = null)
        => Expect(fixture.Subject, _ => fixture.Email.NewWorker(), request, status, prompt, application);

    private static async Task<HttpResponse> Expect(InteractiveAppLogin subject, Func<CancellationToken, TOTPLoginLifecycle> lifecycle,
        HttpRequest request, int status, string? prompt = null, Guid? application = null)
    {
        IActionResult result = await AppLoginHttp.AuthenticateAsync(request, application ?? App, subject, lifecycle, default);
        Assert.AreEqual(status, ((IStatusCodeActionResult)result).StatusCode);
        var response = request.HttpContext.Response;
        Assert.AreEqual("no-store", response.Headers.CacheControl.ToString());
        Assert.AreEqual(status == 200 ? 1 : 0, response.Headers.Authorization.Count);
        Assert.AreEqual(status == 401 ? "Bearer" : string.Empty, response.Headers.WWWAuthenticate.ToString());
        if (prompt is not null)
        {
            Assert.IsInstanceOfType<JsonResult>(result);
            Assert.AreEqual(JsonSerializer.Serialize(new { method = prompt }), JsonSerializer.Serialize(((JsonResult)result).Value));
        }
        else
            Assert.IsInstanceOfType<StatusCodeResult>(result);
        return response;
    }

    [TestMethod]
    public async Task Registered_function_forwards_the_app_scoped_typed_handler()
    {
        using var issuer = IsolatedIssuer();
        using LoginIssuer fixture = new(issuer);
        var function = new Niobium.Identity.API.Server.Authenticate(
            new AppScopedAuthenticator(fixture.Subject, _ => fixture.Email.NewWorker()));
        var delivery = Post(EmailBody(false));
        var prompted = await function.RunAsync(delivery, App, default);
        Assert.AreEqual(202, ((IStatusCodeActionResult)prompted).StatusCode);
        Assert.AreEqual("no-store", delivery.HttpContext.Response.Headers.CacheControl.ToString());
        Assert.AreEqual(JsonSerializer.Serialize(new { method = "email" }),
            JsonSerializer.Serialize(((JsonResult)prompted).Value));
        Assert.IsFalse(delivery.HttpContext.Response.Headers.ContainsKey("Authorization"));
        var malformed = Post(EmailBody(false));
        var refused = await function.RunAsync(malformed, Guid.Empty, default);
        Assert.AreEqual(400, ((IStatusCodeActionResult)refused).StatusCode);
        Assert.IsFalse(malformed.HttpContext.Response.Headers.ContainsKey("Authorization"));
    }

    [TestMethod]
    public async Task AppLoginHttpAdmitsOneCompleteModeBeforeAnyAccountOrDeliveryAccess()
    {
        using var issuer = IsolatedIssuer();
        using LoginIssuer fixture = new(issuer);
        var email = EmailBody(false);
        foreach (Action<HttpRequest> change in new Action<HttpRequest>[]
        {
            r => r.Method = HttpMethods.Get,
            r => r.QueryString = new QueryString("?extra=1"),
            r => r.ContentType = null,
            r => r.ContentType = "text/plain",
            r => r.ContentType = "application/json;charset",
            r => r.ContentType = "application/json;charset=\"\"",
            r => r.Body = new MemoryStream([0x7b, 0x22, 0xff, 0x22, 0x3a, 0x31, 0x7d]),
            r => r.ContentType = "application/problem+json",
            r => r.ContentType = "application/json;charset=iso-8859-1",
            r => r.ContentType = "application/json;charset=utf-8;charset=utf-8",
            r => r.Headers.Append("Content-Type", "application/json"),
            r => r.Headers.ContentEncoding = "gzip",
            r => r.Headers["X-IDT"] = "fictional",
            r => r.Headers.Authorization = "Basic invalid",
            r => r.Headers.Authorization = "Bearer mixed",
            r => r.Headers.Authorization = new[] { "Bearer first", "Bearer second" },
            r => r.ContentLength = 0,
            r => r.ContentLength = 65537,
        })
        {
            var request = Post(email);
            change(request);
            await Expect(fixture, request, 400);
        }

        await Expect(fixture, Post(email), 400, application: Guid.Empty);
        await Expect(fixture, Post(null, "Basic discarded"), 400);
        var mixed = Post(email, "Bearer mixed");
        mixed.ContentLength = 0;
        await Expect(fixture, mixed, 400);
        foreach (string body in new[] { "", "{}", email + "{}", email + new string(' ', 65537),
            """{"logins":[],"\uD800":2}""", """{"logins":[{"\uDC00":1}]}""",
            email.Replace("\"logins\":", "\"logins\":[],\"logins\":", StringComparison.Ordinal),
            email.Replace("\"identity\":", "\"identity\":null,\"identity\":", StringComparison.Ordinal),
            email.Replace("\"identity\":", "\"credential\":null,\"identity\":", StringComparison.Ordinal) })
            await Expect(fixture, Post(body), 400);
        Assert.IsEmpty(fixture.Calls);
        Assert.IsEmpty(fixture.Email.Store.Calls);
        Assert.IsEmpty(fixture.Email.Channel.Windows);
    }

    [TestMethod]
    public async Task AppLoginHttpSingleDispatchAndMaskedFailureResponses()
    {
        using var issuer = IsolatedIssuer();
        using LoginIssuer fixture = new(issuer);
        await Expect(fixture, Post(EmailBody(false)), 202, "email");
        await Expect(fixture, Post(EmailBody(false)), 429);
        Assert.HasCount(1, fixture.Email.Channel.Windows);
        Assert.IsEmpty(fixture.Calls);
        fixture.Email.Policy.Proof = LoginLifecycleProof.Mismatch;
        await Expect(fixture, Post(EmailBody(true)), 401);
        Assert.HasCount(1, fixture.Email.Channel.Windows);
        Assert.IsEmpty(fixture.Calls);

        using LoginIssuer unavailable = new(issuer);
        unavailable.Email.Channel.Outcome = LoginLifecycleDelivery.Unknown;
        await Expect(unavailable, Post(EmailBody(false)), 503);
        Assert.HasCount(1, unavailable.Email.Channel.Windows);
        Assert.IsEmpty(unavailable.Calls);
    }

    [TestMethod]
    public async Task AppLoginHttpOnlyIssuesForAcceptedInteractiveInputAndNeverRenewsBearer()
    {
        using var issuer = IsolatedIssuer();
        using LoginIssuer fixture = new(issuer);
        var interactive = Post(UsernameBody());
        interactive.ContentLength = interactive.Body.Length;
        interactive.ContentType = "application/json; charset=\"UTF-8\"";
        var success = await Expect(fixture, interactive, 200);
        CollectionAssert.AreEqual(new[] { "password", "account", "audit", "issue" }, fixture.Calls);
        fixture.Calls.Clear();
        string assertion = success.Headers.Authorization.ToString();
        Assert.IsTrue(assertion.StartsWith("Bearer ", StringComparison.Ordinal));
        await Expect(fixture, Post(null, assertion), 204);
        await Expect(fixture, Post(null, assertion), 401, application: OtherApp);
        await Expect(fixture, Post(null, "Bearer invalid"), 401);
        await Expect(fixture, Post(UsernameBody(), assertion), 400);
        CollectionAssert.AreEqual(new[] { "account" }, fixture.Calls);
        Assert.IsEmpty(fixture.Email.Store.Calls);
        fixture.Calls.Clear();
        await Expect(fixture, Post(UsernameBody(true, reverse: true)), 401);
        CollectionAssert.AreEqual(new[] { "password", "account" }, fixture.Calls);
    }

    [TestMethod]
    public async Task AppLoginHttpProviderTimeoutDuringUsernameEmailAndBearerReadsIsUnavailable()
    {
        using var issuer = IsolatedIssuer();
        using LoginIssuer fixture = new(issuer);
        var signed = await fixture.SignIn();
        Assert.IsNotNull(signed.Assertion);
        fixture.Calls.Clear();
        fixture.Logins.Setup(l => l.RetrieveAsync(UsernamePartition, Login.BuildRowKey(FixtureUsername), null,
            It.IsAny<CancellationToken>())).ThrowsAsync(new TaskCanceledException());
        await Expect(fixture, Post(UsernameBody()), 503);

        fixture.Users.Setup(u => u.RetrieveAsync(User.BuildPartitionKey(Candidate), User.BuildRowKey(Candidate),
            null, It.IsAny<CancellationToken>())).ThrowsAsync(new OperationCanceledException());
        fixture.Email.Active();
        await Expect(fixture, Post(EmailBody(true)), 503);
        await Expect(fixture, Post(null, "Bearer " + signed.Assertion), 503);
        Assert.IsEmpty(fixture.Calls);
        Assert.IsEmpty(fixture.Email.Channel.Windows);
    }

    [TestMethod]
    public async Task AppLoginHttpCallerCancellationDuringPasswordReadIsPropagated()
    {
        using var issuer = IsolatedIssuer();
        using LoginIssuer fixture = new(issuer);
        using var caller = new CancellationTokenSource();
        fixture.Logins.Setup(l => l.RetrieveAsync(UsernamePartition, Login.BuildRowKey(FixtureUsername), null,
            caller.Token)).Callback(() => caller.Cancel()).ThrowsAsync(new OperationCanceledException(caller.Token));
        var request = Post(UsernameBody());
        await Assert.ThrowsAsync<OperationCanceledException>(() => AppLoginHttp.AuthenticateAsync(request,
            App, fixture.Subject, _ => fixture.Email.NewWorker(), caller.Token));
        Assert.IsEmpty(request.HttpContext.Response.Headers.Authorization);
        Assert.IsEmpty(fixture.Calls);
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task AppLoginHttpDisconnectOrInvocationCancellationStopsAfterSuccessfulLookup(bool disconnect)
    {
        using var issuer = IsolatedIssuer();
        using LoginIssuer fixture = new(issuer);
        using var invocation = new CancellationTokenSource();
        using var connection = new CancellationTokenSource();
        var request = Post(UsernameBody());
        request.HttpContext.RequestAborted = connection.Token;
        CancellationToken lifetime = default;
        fixture.Users.Setup(u => u.RetrieveAsync(User.BuildPartitionKey(Candidate), User.BuildRowKey(Candidate),
            null, It.IsAny<CancellationToken>())).ReturnsAsync(() =>
            {
                (disconnect ? connection : invocation).Cancel();
                return fixture.Account;
            });
        await Assert.ThrowsAsync<OperationCanceledException>(() => AppLoginHttp.AuthenticateAsync(request,
            App, fixture.Subject, token =>
            {
                lifetime = token;
                return fixture.Email.NewWorker();
            }, invocation.Token));
        Assert.IsTrue(lifetime.IsCancellationRequested);
        Assert.IsEmpty(request.HttpContext.Response.Headers.Authorization);
        CollectionAssert.AreEqual(new[] { "password" }, fixture.Calls);
        Assert.IsEmpty(fixture.Email.Channel.Windows);
    }

    [TestMethod]
    public async Task AppLoginHttpMissingPasswordConfigurationUsesSharedUnavailableResponse()
    {
        using var issuer = IsolatedIssuer();
        using LoginIssuer fixture = new(issuer);
        var middleware = new ErrorHandlingMiddleware(NullLogger<ErrorHandlingMiddleware>.Instance);
        foreach (string? key in new string?[] { null, "" })
        {
            fixture.Settings.Setup(c => c.GetSettingAsStringAsync(
                PasswordLoginRequestHandler.SETTING_PASSWORD_HASH_KEY, true)).ReturnsAsync(key);
            var request = Post(UsernameBody());
            HttpResponse response = request.HttpContext.Response;
            using var content = new MemoryStream();
            response.Body = content;
            await middleware.InvokeAsync(request.HttpContext, async context =>
            {
                await AppLoginHttp.AuthenticateAsync(context.Request, App, fixture.Subject, _ => fixture.Email.NewWorker(), default);
                Assert.Fail("Missing configuration should reach the shared middleware.");
            });
            Assert.AreEqual(503, response.StatusCode);
            Assert.AreEqual("no-store", response.Headers.CacheControl.ToString());
            Assert.IsEmpty(response.Headers.Authorization);
            Assert.IsEmpty(response.Headers.WWWAuthenticate);
            string text = Encoding.UTF8.GetString(content.ToArray());
            Assert.IsFalse(text.Contains(PasswordLoginRequestHandler.SETTING_PASSWORD_HASH_KEY, StringComparison.Ordinal));
            Assert.IsFalse(text.Contains(FixturePassword, StringComparison.Ordinal));
        }
        Assert.IsEmpty(fixture.Calls);
    }

    [TestMethod]
    public async Task AppLoginHttpCancellationCannotReturnAnAssertionOrSendEmail()
    {
        using var issuer = IsolatedIssuer();
        using LoginIssuer fixture = new(issuer);
        var request = Post(EmailBody(false));
        await Assert.ThrowsAsync<OperationCanceledException>(() => AppLoginHttp.AuthenticateAsync(request,
            App, fixture.Subject, _ => fixture.Email.NewWorker(), new CancellationToken(true)));
        Assert.IsEmpty(request.HttpContext.Response.Headers.Authorization);
        Assert.IsEmpty(fixture.Calls);
        Assert.IsEmpty(fixture.Email.Store.Calls);
    }
}
