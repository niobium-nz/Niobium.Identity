using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Niobium.Platform;
using Niobium.Platform.Functions;
using ProfileEndpoint = Niobium.Identity.API.Server.Profile;

namespace Niobium.Identity.API.Core.Tests;

public sealed partial class ProfileAuthorizationTests
{
    [TestMethod]
    [DataRow(HttpStatusCode.NotFound, "EntityNotFound", RepositoryFailureKind.Unknown, true)]
    [DataRow(HttpStatusCode.NotFound, "TableNotFound", RepositoryFailureKind.Unavailable, false)]
    [DataRow(HttpStatusCode.Forbidden, "AuthorizationFailure", RepositoryFailureKind.AccessDenied, false)]
    [DataRow(HttpStatusCode.ServiceUnavailable, "ServerBusy", RepositoryFailureKind.Unavailable, false)]
    public async Task Profile_typed_get_distinguishes_known_row_absence_from_dependency_failure(
        HttpStatusCode status, string code, RepositoryFailureKind kind, bool missing)
    {
        using Fixture identity = new();
        using var authorizor = identity.CreateAuthorizor();
        int requests = 0;
        using TypedProfileStorageFixture storage = new((request, _) =>
        {
            Assert.AreEqual(HttpMethod.Get, request.Method);
            requests++;
            return Task.FromResult(TypedProfileStorageFixture.Error(status, code));
        });
        ProfileEndpoint endpoint = new(storage.Repository, authorizor);
        HttpRequest request = Request(identity.IdentityToken(identity.ProfileTenant, identity.User));
        if (missing)
        {
            IActionResult result = await endpoint.GetProfile(request, identity.ProfileTenant, identity.User, CancellationToken.None);
            Assert.IsInstanceOfType<NotFoundResult>(result);
            // The coordinated public GET contract uses the response status only (#42).
            Assert.IsFalse(request.HttpContext.Response.Headers.ContainsKey("Niobium-Profile"));
        }
        else
        {
            var failure = await Assert.ThrowsAsync<RepositoryFailureException>(() =>
                endpoint.GetProfile(request, identity.ProfileTenant, identity.User, CancellationToken.None));
            Assert.AreEqual(kind, failure.Kind);
            Assert.AreEqual(RepositoryWriteOutcome.NotApplicable, failure.WriteOutcome);
            Assert.IsFalse(request.HttpContext.Response.Headers.ContainsKey("Niobium-Profile"));
        }
        Assert.AreEqual("no-store", request.HttpContext.Response.Headers.CacheControl.ToString());
        Assert.AreEqual(1, requests);
    }

    [TestMethod]
    [DataRow(true, HttpStatusCode.Conflict, "EntityAlreadyExists", true, RepositoryFailureKind.AlreadyExists, true)]
    [DataRow(true, HttpStatusCode.Conflict, "EntityAlreadyExists", false, RepositoryFailureKind.AlreadyExists, false)]
    [DataRow(true, HttpStatusCode.Conflict, "OtherConflict", true, RepositoryFailureKind.Conflict, false)]
    [DataRow(false, HttpStatusCode.PreconditionFailed, "UpdateConditionNotSatisfied", true, RepositoryFailureKind.StaleVersion, true)]
    [DataRow(false, HttpStatusCode.PreconditionFailed, "UpdateConditionNotSatisfied", false, RepositoryFailureKind.StaleVersion, false)]
    [DataRow(false, HttpStatusCode.NotFound, "TableNotFound", true, RepositoryFailureKind.Missing, false)]
    public async Task Profile_typed_write_returns_precondition_only_for_confirmed_rejection(
        bool create, HttpStatusCode status, string code, bool singleAttempt, RepositoryFailureKind kind, bool precondition)
    {
        using Fixture identity = new();
        using var authorizor = identity.CreateAuthorizor();
        int reads = 0, writes = 0;
        using TypedProfileStorageFixture storage = new((request, _) =>
        {
            if (request.Method == HttpMethod.Get)
            {
                reads++;
                return Task.FromResult(TypedProfileStorageFixture.Row(identity.ProfileTenant, identity.User));
            }
            writes++;
            return Task.FromResult(TypedProfileStorageFixture.Error(status, code));
        }, singleAttempt);
        ProfileEndpoint endpoint = new(storage.Repository, authorizor);
        HttpRequest request = Request(identity.IdentityToken(identity.ProfileTenant, identity.User),
            """{"Name":"fictional-update"}""", create ? "*" : null);
        if (precondition)
        {
            var result = await endpoint.SetProfile(request, identity.ProfileTenant, identity.User, CancellationToken.None);
            Assert.AreEqual(412, ((IStatusCodeActionResult)result).StatusCode);
        }
        else
        {
            var failure = await Assert.ThrowsAsync<RepositoryFailureException>(() =>
                endpoint.SetProfile(request, identity.ProfileTenant, identity.User, CancellationToken.None));
            Assert.AreEqual(kind, failure.Kind);
            Assert.AreEqual(singleAttempt ? RepositoryWriteOutcome.NotCommitted : RepositoryWriteOutcome.PossiblyCommitted,
                failure.WriteOutcome);
        }
        Assert.AreEqual(create ? 0 : 1, reads);
        Assert.AreEqual(1, writes);
    }

    [TestMethod]
    [DataRow("read", HttpStatusCode.Unauthorized, "AuthenticationFailed", true)]
    [DataRow("merge", HttpStatusCode.Forbidden, "AuthorizationFailure", true)]
    [DataRow("merge", HttpStatusCode.NotFound, "TableNotFound", true)]
    [DataRow("merge", HttpStatusCode.NotFound, "EntityNotFound", false)]
    [DataRow("merge", HttpStatusCode.PreconditionFailed, "UpdateConditionNotSatisfied", false)]
    [DataRow("create", HttpStatusCode.Conflict, "EntityAlreadyExists", false)]
    [DataRow("create", HttpStatusCode.ServiceUnavailable, "ServerBusy", false)]
    public async Task Profile_shared_boundary_sanitizes_dependency_failures_and_uncertain_writes(
        string operation, HttpStatusCode status, string code, bool failRead)
    {
        using Fixture identity = new();
        using var authorizor = identity.CreateAuthorizor();
        int reads = 0, writes = 0;
        using TypedProfileStorageFixture storage = new((request, _) =>
        {
            if (request.Method == HttpMethod.Get)
            {
                reads++;
                if (!failRead)
                    return Task.FromResult(TypedProfileStorageFixture.Row(identity.ProfileTenant, identity.User));
            }
            else
                writes++;
            return Task.FromResult(TypedProfileStorageFixture.Error(status, code));
        }, singleAttempt: status is not (HttpStatusCode.PreconditionFailed or HttpStatusCode.Conflict));
        ProfileEndpoint endpoint = new(storage.Repository, authorizor);
        HttpRequest request = Request(identity.IdentityToken(identity.ProfileTenant, identity.User),
            operation == "read" ? null : """{"Name":"fictional-update"}""", operation == "create" ? "*" : null);
        await AssertProfileUnavailableAsync(request, () => operation == "read"
            ? endpoint.GetProfile(request, identity.ProfileTenant, identity.User, CancellationToken.None)
            : endpoint.SetProfile(request, identity.ProfileTenant, identity.User, CancellationToken.None));
        Assert.AreEqual(operation == "create" ? 0 : 1, reads);
        Assert.AreEqual(failRead ? 0 : 1, writes);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task Profile_point_read_observes_caller_cancellation_before_any_write(bool merge)
    {
        using Fixture identity = new();
        using var authorizor = identity.CreateAuthorizor();
        using CancellationTokenSource source = new();
        int requests = 0;
        using TypedProfileStorageFixture storage = new((message, _) =>
        {
            Assert.AreEqual(HttpMethod.Get, message.Method);
            requests++;
            source.Cancel();
            return Task.FromCanceled<HttpResponseMessage>(source.Token);
        });
        ProfileEndpoint endpoint = new(storage.Repository, authorizor);
        HttpRequest request = Request(identity.IdentityToken(identity.ProfileTenant, identity.User),
            merge ? """{"Name":"fictional-update"}""" : null, null);
        await Assert.ThrowsAsync<OperationCanceledException>(() => merge
            ? endpoint.SetProfile(request, identity.ProfileTenant, identity.User, source.Token)
            : endpoint.GetProfile(request, identity.ProfileTenant, identity.User, source.Token));
        storage.Factory.Verify(f => f.CreateClientAsync(It.IsAny<IEnumerable<DatabasePermissions>>(),
            TypedProfileStorageFixture.Table, identity.ProfileTenant.ToString("D"), source.Token), Times.Once);
        Assert.AreEqual(1, requests);
    }

    private static async Task AssertProfileUnavailableAsync(HttpRequest request, Func<Task<IActionResult>> invoke)
    {
        ServiceCollection services = new();
        services.AddSingleton(new ErrorHandlingMiddleware(NullLogger<ErrorHandlingMiddleware>.Instance));
        using ServiceProvider provider = services.BuildServiceProvider();
        FunctionMiddlewareAdaptor<ErrorHandlingMiddleware> adaptor = new(provider);
        Mock<FunctionContext> context = new(MockBehavior.Strict);
        context.SetupGet(c => c.Items).Returns(new Dictionary<object, object> { ["HttpRequestContext"] = request.HttpContext });
        HttpResponse response = request.HttpContext.Response;
        using MemoryStream body = new();
        response.Body = body;
        await adaptor.Invoke(context.Object, _ => invoke());
        Assert.AreEqual(StatusCodes.Status503ServiceUnavailable, response.StatusCode);
        Assert.AreEqual("no-store", response.Headers.CacheControl.ToString());
        Assert.IsFalse(response.Headers.ContainsKey("Niobium-Profile"));
        using JsonDocument result = JsonDocument.Parse(body.ToArray());
        Assert.AreEqual(503, result.RootElement.GetProperty("code").GetInt32());
        Assert.AreEqual("The service is temporarily unavailable.", result.RootElement.GetProperty("message").GetString());
    }
}
