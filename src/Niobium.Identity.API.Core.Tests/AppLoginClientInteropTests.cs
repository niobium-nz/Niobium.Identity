using System.Net;
using System.Reflection;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Niobium.Channel.Identity;
using Niobium.Identity;

namespace Niobium.Identity.API.Core.Tests;

public sealed partial class TOTPLoginLifecycleTests
{
    // Exercise the published internal client exactly as the framework's AppLoginTypedClientTests do.
    // Only TestServer handles these requests. No credential values cross into the test observations.
    private static async Task WithAppClient(LoginIssuer fixture, Func<IAppLoginClient, Task> inspect)
    {
        const string origin = "https://identity.example.invalid";
        var builder = WebApplication.CreateEmptyBuilder(new());
        builder.WebHost.UseTestServer();
        builder.Services.AddControllers();
        await using var server = builder.Build();
        server.MapPost("/applications/{app:guid}/auth", async (Guid app, HttpContext context) =>
        {
            Assert.IsTrue(app == App && context.Request.Path == $"/applications/{App:D}/auth");
            Assert.IsTrue(context.Request.IsHttps && context.Request.Host.Value == new Uri(origin).Authority);
            // Check the final headers before the client can return on headers alone.
            var response = context.Response;
            response.OnStarting(() =>
            {
                Assert.AreEqual("no-store", response.Headers.CacheControl.ToString());
                Assert.AreEqual(response.StatusCode == 200 ? 1 : 0, response.Headers.Authorization.Count);
                Assert.IsTrue(response.StatusCode == 401 ? response.Headers.WWWAuthenticate.ToString() == "Bearer"
                    : response.Headers.WWWAuthenticate.Count == 0);
                return Task.CompletedTask;
            });
            var result = await AppLoginHttp.AuthenticateAsync(context.Request, app, fixture.Subject,
                _ => fixture.Email.NewWorker(), context.RequestAborted);
            await result.ExecuteResultAsync(new ActionContext { HttpContext = context });
        });
        await server.StartAsync();
        using var http = server.GetTestClient();
        http.DefaultRequestHeaders.Add("CF-Connecting-IP", TestIP);
        var type = typeof(IAppLoginClient).Assembly.GetType("Niobium.Channel.Identity.AppLoginClient", throwOnError: true)!;
        var client = (IAppLoginClient)Activator.CreateInstance(type, BindingFlags.Instance | BindingFlags.NonPublic,
            binder: null, args: [http, new IdentityAssertionOptions(App, origin, "/legacy-only")], culture: null)!;
        await inspect(client);
    }

    private static async Task CheckAppResponse(IAppLoginClient client, AppLoginRequest request,
        HttpStatusCode status, AppLoginOutcome outcome)
    {
        var response = await client.AuthenticateAsync(request);
        Assert.AreEqual(status, response.StatusCode);
        Assert.AreEqual(outcome, response.Outcome);
        Assert.AreEqual(outcome == AppLoginOutcome.DeliveryAccepted ? AuthenticationKind.Email : (AuthenticationKind?)null,
            response.RequestedMethod);
        // The structural client never authenticates a consumer, even for a real signed header.
        Assert.IsNull(response.AssertionResponse);
    }

    [TestMethod]
    public async Task AppLoginClientClassifiesEmailPromptThrottleVerificationAndReplay()
    {
        using var issuer = IsolatedIssuer();
        using LoginIssuer fixture = new(issuer);
        await WithAppClient(fixture, async client =>
        {
            var delivery = AppLoginRequest.Create(AppLoginEntry.EmailDelivery(Mailbox));
            var verify = AppLoginRequest.Create(AppLoginEntry.EmailVerification(Mailbox, FictionalCode));
            await CheckAppResponse(client, delivery, HttpStatusCode.Accepted, AppLoginOutcome.DeliveryAccepted);
            await CheckAppResponse(client, delivery, HttpStatusCode.TooManyRequests, AppLoginOutcome.Throttled);
            Assert.IsEmpty(fixture.Calls);
            await CheckAppResponse(client, verify, HttpStatusCode.OK, AppLoginOutcome.InteractiveAssertionCandidate);
            await CheckAppResponse(client, verify, HttpStatusCode.Unauthorized, AppLoginOutcome.RejectedCredentials);
            Assert.HasCount(1, fixture.Email.Channel.Windows);
            Assert.AreEqual(1, fixture.Email.Policy.CheckCalls);
            CollectionAssert.AreEqual(new[] { "account", "audit", "issue" }, fixture.Calls);
        });
    }

    [TestMethod]
    public async Task AppLoginClientPreservesExactPasswordAndRejectsBothOrdersOfAnUnsupportedPair()
    {
        using var issuer = IsolatedIssuer();
        using LoginIssuer fixture = new(issuer);
        await WithAppClient(fixture, async client =>
        {
            var primary = AppLoginEntry.Username(FixtureUsername, FixturePassword);
            var other = AppLoginEntry.Authenticator(FictionalCode);
            foreach (var pair in new[] { AppLoginRequest.Create(primary, other), AppLoginRequest.Create(other, primary) })
            {
                await CheckAppResponse(client, pair, HttpStatusCode.Unauthorized, AppLoginOutcome.RejectedCredentials);
                CollectionAssert.AreEqual(new[] { "password", "account" }, fixture.Calls);
                fixture.Calls.Clear();
            }
            await CheckAppResponse(client, AppLoginRequest.Create(primary), HttpStatusCode.OK,
                AppLoginOutcome.InteractiveAssertionCandidate);
            CollectionAssert.AreEqual(new[] { "password", "account", "audit", "issue" }, fixture.Calls);
            Assert.IsEmpty(fixture.Email.Store.Calls);
        });
    }

    [TestMethod]
    public async Task AppLoginClientDistinguishesMalformedOversizeRequestFromUnconfirmedDelivery()
    {
        using var issuer = IsolatedIssuer();
        using LoginIssuer fixture = new(issuer);
        await WithAppClient(fixture, async client =>
        {
            // The shared factory validates the request shape. Identity bounds encoded bytes separately.
            var oversized = AppLoginRequest.Create(AppLoginEntry.Username(FixtureUsername, new string('a', 65536)));
            await CheckAppResponse(client, oversized, HttpStatusCode.BadRequest, AppLoginOutcome.MalformedRequest);
            Assert.IsEmpty(fixture.Email.Store.Calls);
            fixture.Email.Channel.Outcome = LoginLifecycleDelivery.Unknown;
            await CheckAppResponse(client, AppLoginRequest.Create(AppLoginEntry.EmailDelivery(Mailbox)),
                HttpStatusCode.ServiceUnavailable, AppLoginOutcome.DependencyUnavailable);
            Assert.HasCount(1, fixture.Email.Channel.Windows);
            Assert.IsEmpty(fixture.Calls);
        });
    }
}
