using System.Net;
using System.Text;
using System.Text.Json;
using Azure;
using Azure.Core.Pipeline;
using Azure.Data.Tables;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Niobium.Database.StorageTable;
using Niobium.Platform;
using Niobium.Platform.Identity;

namespace Niobium.Identity.API.Core.Tests;

/// <summary>Current audit composition, signed repository and non-forwarding invented HTTP only; no real assertion issuer.</summary>
[TestClass]
public sealed class CurrentAuditRepositoryModeTests
{
    private static readonly Guid ApplicationId = new("11111111-1111-4111-8111-111111111111");
    private static readonly Guid UserId = new("22222222-2222-4222-8222-222222222222");
    private static readonly string Partition = User.BuildPartitionKey(UserId);
    private static readonly string RowKey = User.BuildRowKey(UserId);
    private const string Table = "FictionalAuditUsers";
    private const string Before = "W/\"fictional-before\"";
    private const string After = "W/\"fictional-after\"";
    private const string FirstIP = "192.0.2.20";
    private const string OldLastIP = "192.0.2.30";
    private const string NewLastIP = "192.0.2.40";
    private const string Placeholder = "fictional-nonusable-assertion-placeholder";
    private static readonly DateTimeOffset Created = new(2030, 1, 2, 3, 4, 5, TimeSpan.Zero);

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task CurrentAuditSuccessUsesOneConditionalWriteBeforeResponse(bool semantic)
    {
        using AuditFixture fixture = new(semantic, HttpStatusCode.NoContent);
        IActionResult result = await fixture.AuthenticateAsync();
        Assert.IsInstanceOfType<OkResult>(result);
        Assert.AreEqual("Bearer " + Placeholder, fixture.Context.Response.Headers.Authorization.Single());
        fixture.AssertExactComposition();
    }

    [TestMethod]
    [DataRow(false, HttpStatusCode.PreconditionFailed)]
    [DataRow(true, HttpStatusCode.PreconditionFailed)]
    [DataRow(false, HttpStatusCode.ServiceUnavailable)]
    [DataRow(true, HttpStatusCode.ServiceUnavailable)]
    public async Task CurrentAuditFailureNeverExposesPlaceholderOrRepeatsWrite(bool semantic, HttpStatusCode status)
    {
        using AuditFixture fixture = new(semantic, status);
        if (semantic)
        {
            RepositoryFailureException failure = await Assert.ThrowsAsync<RepositoryFailureException>(() => fixture.AuthenticateAsync());
            Assert.AreEqual(status == HttpStatusCode.PreconditionFailed ? RepositoryFailureKind.StaleVersion : RepositoryFailureKind.Unavailable, failure.Kind);
            Assert.AreEqual(status == HttpStatusCode.PreconditionFailed ? RepositoryWriteOutcome.NotCommitted : RepositoryWriteOutcome.PossiblyCommitted, failure.WriteOutcome);
        }
        else
        {
            RequestFailedException failure = await Assert.ThrowsAsync<RequestFailedException>(() => fixture.AuthenticateAsync());
            Assert.AreEqual((int)status, failure.Status);
        }
        Assert.IsFalse(fixture.Context.Response.Headers.ContainsKey("Authorization"));
        fixture.AssertExactComposition();
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task CurrentAuditCancellationNeverExposesPlaceholderOrRepeatsWrite(bool semantic)
    {
        using AuditFixture fixture = new(semantic, HttpStatusCode.NoContent, cancelAfterWrite: true);
        try
        {
            await fixture.AuthenticateAsync();
            Assert.Fail("Cancellation cannot produce a successful assertion response.");
        }
        catch (OperationCanceledException)
        {
            // Caller cancellation observed by current audit/output boundary.
        }
        catch (RepositoryFailureException failure) when (semantic)
        {
            Assert.AreEqual(RepositoryFailureKind.Cancelled, failure.Kind);
            Assert.AreEqual(RepositoryWriteOutcome.PossiblyCommitted, failure.WriteOutcome);
        }
        Assert.IsTrue(fixture.Token.IsCancellationRequested);
        Assert.IsFalse(fixture.Context.Response.Headers.ContainsKey("Authorization"));
        fixture.AssertExactComposition();
    }

    private sealed class AuditFixture : IDisposable
    {
        private readonly CancellationTokenSource cancellation = new();
        private readonly Mock<IAzureTableClientFactory> factory = new(MockBehavior.Strict);
        private readonly Mock<IDomainRepository<AuthenticationDomain, User>> domains = new(MockBehavior.Strict);
        private readonly Mock<ITokenBuilder> placeholder = new(MockBehavior.Strict);
        private readonly Mock<ILoginRequestHandler> handler = new(MockBehavior.Strict);
        private readonly InventedHandler transport;
        private readonly Authenticator authenticator;
        internal DefaultHttpContext Context { get; } = new();
        internal CancellationToken Token => cancellation.Token;

        internal AuditFixture(bool semantic, HttpStatusCode status, bool cancelAfterWrite = false)
        {
            // The endpoint cannot be reached: every SDK call is intercepted in memory.
            // Its inert literal only satisfies the SDK constructor, and confers no access.
            transport = new(Context, cancellation, status, cancelAfterWrite);
            TableClientOptions options = new() { Transport = new HttpClientTransport(transport) };
            options.Retry.MaxRetries = 0;
            TableServiceClient storage = new(new Uri("https://fixture.invalid"), new AzureSasCredential("sig=fictional"), options);
            factory.SetupGet(f => f.ReportSemanticFailures).Returns(semantic);
            factory.SetupGet(f => f.GuaranteesSingleAttemptWrites).Returns(semantic);
            factory.Setup(f => f.CreateClientAsync(It.Is<IEnumerable<DatabasePermissions>>(p => p.SequenceEqual(new[] { DatabasePermissions.Query })),
                Table, Partition, It.IsAny<CancellationToken>())).ReturnsAsync(storage);
            factory.Setup(f => f.CreateClientAsync(It.Is<IEnumerable<DatabasePermissions>>(p => p.SequenceEqual(new[] { DatabasePermissions.Update })),
                Table, null, It.IsAny<CancellationToken>())).ReturnsAsync(storage);
            CloudTableRepository<User> repository = new(factory.Object, NullLogger<CloudTableRepository<User>>.Instance) { TableName = Table };

            // No supplied password, proof, identity provider, credential validator, or real token builder.
            handler.Setup(h => h.CanHandle(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string?>())).Returns(true);
            handler.Setup(h => h.HandleAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string?>(), NewLastIP))
                .ReturnsAsync(new LoginResult { App = ApplicationId, User = UserId });
            placeholder.Setup(b => b.BuildAsync(ApplicationId, UserId.ToKey(), null, ApplicationId.ToString(), null))
                .ReturnsAsync(Placeholder);
            domains.Setup(d => d.GetAsync(Partition, RowKey, false, Token)).ReturnsAsync(() =>
            {
                AuthenticationDomain domain = new(new(() => repository), [], new(() => placeholder.Object));
                domain.Initialize(Partition, RowKey);
                return domain;
            });
            authenticator = new(new(() => domains.Object), [handler.Object]);
            Context.Request.Headers.Authorization = "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes("fictional:placeholder"));
            Context.Request.Headers["CF-Connecting-IP"] = NewLastIP;
        }

        internal Task<IActionResult> AuthenticateAsync() => authenticator.AuthenticateAsync(Context.Request, Token);

        internal void AssertExactComposition()
        {
            Assert.AreEqual(2, transport.Reads);
            Assert.AreEqual(1, transport.Writes);
            Assert.AreEqual(3, transport.Total);
            factory.Verify(f => f.CreateClientAsync(It.Is<IEnumerable<DatabasePermissions>>(p => p.SequenceEqual(new[] { DatabasePermissions.Query })),
                Table, Partition, It.IsAny<CancellationToken>()), Times.Exactly(2));
            factory.Verify(f => f.CreateClientAsync(It.Is<IEnumerable<DatabasePermissions>>(p => p.SequenceEqual(new[] { DatabasePermissions.Update })),
                Table, null, It.IsAny<CancellationToken>()), Times.Once);
            domains.Verify(d => d.GetAsync(Partition, RowKey, false, Token), Times.Exactly(2));
            placeholder.Verify(b => b.BuildAsync(ApplicationId, UserId.ToKey(), null, ApplicationId.ToString(), null), Times.Once);
            handler.Verify(h => h.HandleAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string?>(), NewLastIP), Times.Once);
        }

        public void Dispose()
        {
            transport.Dispose();
            cancellation.Dispose();
        }
    }

    private sealed class InventedHandler(DefaultHttpContext context, CancellationTokenSource cancellation,
        HttpStatusCode status, bool cancelAfterWrite) : HttpMessageHandler
    {
        internal int Total { get; private set; }
        internal int Reads { get; private set; }
        internal int Writes { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Total++;
            Assert.IsNotNull(request.RequestUri);
            Assert.AreEqual("fixture.invalid", request.RequestUri.Host);
            Assert.AreEqual($"/{Table}(PartitionKey='{Partition}',RowKey='{RowKey}')", Uri.UnescapeDataString(request.RequestUri.AbsolutePath));
            Assert.IsNull(request.Headers.Authorization);
            Assert.IsFalse(context.Response.Headers.ContainsKey("Authorization"));
            if (Total is 1 or 2)
            {
                Reads++;
                Assert.AreEqual(HttpMethod.Get, request.Method);
                Assert.IsNull(request.Content);
                var row = new Dictionary<string, object>
                {
                    ["odata.etag"] = Before, ["PartitionKey"] = Partition, ["RowKey"] = RowKey,
                    ["Disabled"] = false, ["FirstIP"] = FirstIP, ["LastIP"] = OldLastIP,
                    ["Created@odata.type"] = "Edm.DateTime", ["Created"] = Created,
                };
                HttpResponseMessage response = new(HttpStatusCode.OK) { Content = Json(row) };
                response.Headers.TryAddWithoutValidation("ETag", Before);
                return response;
            }
            Assert.AreEqual(3, Total, "No additional SDK operation is permitted.");
            Writes++;
            Assert.AreEqual(HttpMethod.Put, request.Method);
            Assert.AreEqual(Before, request.Headers.GetValues("If-Match").Single());
            Assert.IsNotNull(request.Content);
            using JsonDocument body = JsonDocument.Parse(await request.Content.ReadAsStringAsync(token));
            Assert.AreEqual(Partition, body.RootElement.GetProperty("PartitionKey").GetString());
            Assert.AreEqual(RowKey, body.RootElement.GetProperty("RowKey").GetString());
            Assert.IsFalse(body.RootElement.GetProperty("Disabled").GetBoolean());
            Assert.AreEqual(FirstIP, body.RootElement.GetProperty("FirstIP").GetString());
            Assert.AreEqual(NewLastIP, body.RootElement.GetProperty("LastIP").GetString());
            Assert.AreEqual(Created, body.RootElement.GetProperty("Created").GetDateTimeOffset());
            Assert.IsFalse(body.RootElement.TryGetProperty("Credentials", out _));
            if (cancelAfterWrite)
                cancellation.Cancel();
            if (status == HttpStatusCode.NoContent)
            {
                HttpResponseMessage response = new(status);
                response.Headers.TryAddWithoutValidation("ETag", After);
                return response;
            }
            string code = status == HttpStatusCode.PreconditionFailed ? "UpdateConditionNotSatisfied" : "ServerBusy";
            HttpResponseMessage failure = new(status)
            {
                Content = Json(new Dictionary<string, object> { ["odata.error"] = new { code, message = new { lang = "en", value = "fictional" } } }),
            };
            failure.Headers.TryAddWithoutValidation("x-ms-error-code", code);
            return failure;
        }

        private static StringContent Json(object body) => new(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
    }
}
