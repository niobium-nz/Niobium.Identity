using System.Net;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Infrastructure;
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
            // Server marker remains during shared client/consumer migration (#42).
            Assert.AreEqual("missing", request.HttpContext.Response.Headers["Niobium-Profile"].ToString());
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
}
