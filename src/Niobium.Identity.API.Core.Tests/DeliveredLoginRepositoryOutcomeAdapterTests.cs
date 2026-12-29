using Azure;
using System.Net;
using System.Text;
using System.Text.Json;
using Azure.Core.Pipeline;
using Azure.Data.Tables;
using Moq;
using Niobium.Database.StorageTable;

namespace Niobium.Identity.API.Core.Tests;

/// <summary>Actual signed repository and SDK paths with a private, non-forwarding invented response handler.</summary>
[TestClass]
public sealed class DeliveredLoginRepositoryOutcomeAdapterTests
{
    private static readonly DeliveredLoginKey Key = new("fictional-partition", "fictional-row");
    private static readonly Guid FictionalUser = new("11111111-1111-4111-8111-111111111111");
    private static readonly Guid FictionalMarker = new("22222222-2222-4222-8222-222222222222");
    private const string Before = "W/\"fictional-before\"";
    private const string After = "W/\"fictional-after\"";
    private const string Opaque = "fictional-opaque-value";
    private static readonly string[] SparseFields = ["PartitionKey", "RowKey", "Credentials", "AttemptsLeft"];

    [TestMethod]
    public async Task UnqualifiedFactoryNeverObtainsAClient()
    {
        foreach ((bool mode, bool single) in new[] { (false, false), (false, true), (true, false) })
        {
            using Fixture fixture = new() { Mode = mode, Single = single };
            Assert.AreEqual(LoginLifecycleReadOutcome.Unknown, (await fixture.Adapter.ReadLoginAsync(Key, default)).Outcome);
            Assert.AreEqual(LoginLifecycleReadOutcome.Unknown, (await fixture.Adapter.ReadUserAsync(FictionalUser, default)).Outcome);
            Assert.AreEqual(LoginLifecycleWriteOutcome.Unknown, await fixture.Adapter.WriteCredentialAsync(Key, Before, Opaque, 2, default));
            fixture.Factory.Verify(f => f.CreateClientAsync(It.IsAny<IEnumerable<DatabasePermissions>>(),
                It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Never);
            Assert.AreEqual(0, fixture.Handler.Calls);
        }
    }

    [TestMethod]
    public async Task CompleteExactLoginObservationPreservesExplicitAndOmittedFields()
    {
        using Fixture fixture = new();
        Dictionary<string, object> row = Row(Key);
        row["User@odata.type"] = "Edm.Guid"; row["User"] = FictionalUser;
        row["RegistrationPending"] = false;
        row["RegistrationID@odata.type"] = "Edm.Guid"; row["RegistrationID"] = FictionalMarker;
        row["Credentials"] = Opaque; row["AttemptsLeft"] = 2;
        fixture.ExpectRead(nameof(Login), Key, () => Success(row));
        var present = await fixture.Adapter.ReadLoginAsync(Key, default);
        Assert.AreEqual(LoginLifecycleReadOutcome.Present, present.Outcome);
        Assert.IsNotNull(present.Snapshot); Assert.AreEqual(Key, present.Snapshot.Key);
        Assert.AreEqual(Before, present.Snapshot.Version);
        Assert.AreEqual(LegacyGuidField.Present(FictionalUser), present.Snapshot.User);
        Assert.AreEqual(LegacyPendingField.False, present.Snapshot.Pending);
        Assert.AreEqual(LegacyGuidField.Present(FictionalMarker), present.Snapshot.Registration);
        Assert.IsTrue(present.Snapshot.CredentialsObserved);
        Assert.AreEqual(Opaque, present.Snapshot.Credentials); Assert.AreEqual(2, present.Snapshot.AttemptsLeft);
        Assert.IsNull(present.Snapshot.LegacyPreparation);

        row.Remove("RegistrationPending"); row.Remove("RegistrationID"); row.Remove("RegistrationID@odata.type");
        row.Remove("Credentials"); row.Remove("AttemptsLeft");
        fixture.ExpectRead(nameof(Login), Key, () => Success(row));
        present = await fixture.Adapter.ReadLoginAsync(Key, default);
        Assert.AreEqual(LoginLifecycleReadOutcome.Present, present.Outcome);
        Assert.IsNotNull(present.Snapshot); Assert.AreEqual(LegacyPendingField.Missing, present.Snapshot.Pending);
        Assert.AreEqual(LegacyGuidFieldState.Missing, present.Snapshot.Registration.State);
        Assert.IsFalse(present.Snapshot.CredentialsObserved);
        Assert.IsNull(present.Snapshot.Credentials); Assert.IsNull(present.Snapshot.AttemptsLeft);
        Assert.IsNull(present.Snapshot.LegacyPreparation);
        fixture.AssertCalls(2);
    }

    [TestMethod]
    public async Task MissingRowIsDistinctFromUnavailableMalformedAndOtherKey()
    {
        using Fixture fixture = new();
        fixture.ExpectRead(nameof(Login), Key, () => Failure(HttpStatusCode.NotFound, "EntityNotFound"));
        Assert.AreEqual(LoginLifecycleReadOutcome.Missing, (await fixture.Adapter.ReadLoginAsync(Key, default)).Outcome);
        fixture.ExpectRead(nameof(Login), Key, () => Failure(HttpStatusCode.NotFound, "TableNotFound"));
        Assert.AreEqual(LoginLifecycleReadOutcome.Unknown, (await fixture.Adapter.ReadLoginAsync(Key, default)).Outcome);
        fixture.ExpectRead(nameof(Login), Key, () => Failure(HttpStatusCode.Forbidden, "AuthorizationFailure"));
        Assert.AreEqual(LoginLifecycleReadOutcome.Unknown, (await fixture.Adapter.ReadLoginAsync(Key, default)).Outcome);
        fixture.ExpectRead(nameof(Login), Key, () => Success(Row(new(Key.Partition, "other-fictional-row"))));
        Assert.AreEqual(LoginLifecycleReadOutcome.Unknown, (await fixture.Adapter.ReadLoginAsync(Key, default)).Outcome);

        var malformed = Row(Key);
        malformed["User"] = "fictional-wrong-type"; malformed["RegistrationPending"] = 1;
        malformed["RegistrationID"] = "fictional-wrong-type"; malformed["Credentials"] = 3;
        fixture.ExpectRead(nameof(Login), Key, () => Success(malformed));
        var result = await fixture.Adapter.ReadLoginAsync(Key, default);
        Assert.AreEqual(LoginLifecycleReadOutcome.Present, result.Outcome);
        Assert.IsNotNull(result.Snapshot);
        Assert.AreEqual(LegacyGuidFieldState.Invalid, result.Snapshot.User.State);
        Assert.AreEqual(LegacyGuidFieldState.Invalid, result.Snapshot.Registration.State);
        Assert.AreEqual(LegacyPendingField.Invalid, result.Snapshot.Pending);
        Assert.IsFalse(result.Snapshot.CredentialsObserved); Assert.IsNull(result.Snapshot.Credentials);
        malformed["AttemptsLeft"] = "fictional-wrong-type";
        fixture.ExpectRead(nameof(Login), Key, () => Success(malformed));
        Assert.AreEqual(LoginLifecycleReadOutcome.Unknown, (await fixture.Adapter.ReadLoginAsync(Key, default)).Outcome);
        malformed.Remove("AttemptsLeft"); malformed["registrationPending"] = false;
        fixture.ExpectRead(nameof(Login), Key, () => Success(malformed));
        Assert.AreEqual(LoginLifecycleReadOutcome.Unknown, (await fixture.Adapter.ReadLoginAsync(Key, default)).Outcome);
        fixture.AssertCalls(7);
    }

    [TestMethod]
    public async Task UserObservationNeverTurnsOmittedOrMalformedDisabledIntoActive()
    {
        using Fixture fixture = new();
        DeliveredLoginKey userKey = new(User.BuildPartitionKey(FictionalUser), User.BuildRowKey(FictionalUser));
        var raw = Row(userKey);
        fixture.ExpectRead(nameof(User), userKey, () => Success(raw));
        var result = await fixture.Adapter.ReadUserAsync(FictionalUser, default);
        Assert.AreEqual(LoginLifecycleReadOutcome.Present, result.Outcome);
        Assert.AreEqual(FictionalUser, result.UserId);
        Assert.IsNull(result.Disabled); Assert.AreEqual(LegacyGuidFieldState.Missing, result.Registration.State);
        raw["Disabled"] = false; raw["RegistrationID@odata.type"] = "Edm.Guid"; raw["RegistrationID"] = FictionalMarker;
        fixture.ExpectRead(nameof(User), userKey, () => Success(raw));
        result = await fixture.Adapter.ReadUserAsync(FictionalUser, default);
        Assert.AreEqual(false, result.Disabled); Assert.AreEqual(LegacyGuidField.Present(FictionalMarker), result.Registration);
        raw["Disabled"] = true;
        fixture.ExpectRead(nameof(User), userKey, () => Success(raw));
        Assert.AreEqual(true, (await fixture.Adapter.ReadUserAsync(FictionalUser, default)).Disabled);
        raw["Disabled"] = "fictional-wrong-type";
        fixture.ExpectRead(nameof(User), userKey, () => Success(raw));
        Assert.IsNull((await fixture.Adapter.ReadUserAsync(FictionalUser, default)).Disabled);
        fixture.ExpectRead(nameof(User), userKey, () => Failure(HttpStatusCode.NotFound, "EntityNotFound"));
        Assert.AreEqual(LoginLifecycleReadOutcome.Missing, (await fixture.Adapter.ReadUserAsync(FictionalUser, default)).Outcome);
        fixture.ExpectRead(nameof(User), userKey, () => Failure(HttpStatusCode.NotFound, "TableNotFound"));
        Assert.AreEqual(LoginLifecycleReadOutcome.Unknown, (await fixture.Adapter.ReadUserAsync(FictionalUser, default)).Outcome);
        fixture.AssertCalls(6);
    }

    [TestMethod]
    public async Task ConditionalSingletonMergeUsesOnlyExactOpaqueFieldsAndAcknowledgement()
    {
        using Fixture fixture = new();
        var winner = Row(Key);
        winner["odata.etag"] = After; winner["Credentials"] = Opaque; winner["AttemptsLeft"] = 2;
        fixture.ExpectWrite(HttpStatusCode.NoContent, After);
        fixture.ExpectRead(nameof(Login), Key, () => Success(winner));
        Assert.AreEqual(LoginLifecycleWriteOutcome.Confirmed, await fixture.Adapter.WriteCredentialAsync(Key, Before, Opaque, 2, default));
        // The generic update projection does not include a response ETag.
        // The distinct exact read, not the echoed outgoing fields, qualifies it.
        fixture.ExpectWrite(HttpStatusCode.NoContent);
        fixture.ExpectRead(nameof(Login), Key, () => Success(winner));
        Assert.AreEqual(LoginLifecycleWriteOutcome.Confirmed, await fixture.Adapter.WriteCredentialAsync(Key, Before, Opaque, 2, default));
        winner["odata.etag"] = Before;
        fixture.ExpectWrite(HttpStatusCode.NoContent, Before);
        fixture.ExpectRead(nameof(Login), Key, () => Success(winner));
        Assert.AreEqual(LoginLifecycleWriteOutcome.Unknown, await fixture.Adapter.WriteCredentialAsync(Key, Before, Opaque, 2, default));
        winner["odata.etag"] = After; winner["AttemptsLeft"] = 3;
        fixture.ExpectWrite(HttpStatusCode.NoContent, After);
        fixture.ExpectRead(nameof(Login), Key, () => Success(winner));
        Assert.AreEqual(LoginLifecycleWriteOutcome.Unknown, await fixture.Adapter.WriteCredentialAsync(Key, Before, Opaque, 2, default));
        fixture.ExpectWrite(HttpStatusCode.NoContent, After);
        fixture.ExpectRead(nameof(Login), Key, () => Failure(HttpStatusCode.NotFound, "EntityNotFound"));
        Assert.AreEqual(LoginLifecycleWriteOutcome.Unknown, await fixture.Adapter.WriteCredentialAsync(Key, Before, Opaque, 2, default));
        foreach (string version in new[] { "*", " * ", "", " ", " " + Before })
            Assert.AreEqual(LoginLifecycleWriteOutcome.Unknown, await fixture.Adapter.WriteCredentialAsync(Key, version, Opaque, 2, default));
        Assert.AreEqual(LoginLifecycleWriteOutcome.Unknown, await fixture.Adapter.WriteCredentialAsync(Key, Before, Opaque, -1, default));
        Assert.AreEqual(LoginLifecycleWriteOutcome.Unknown, await fixture.Adapter.WriteCredentialAsync(Key, Before, Opaque, 6, default));
        Assert.AreEqual(LoginLifecycleWriteOutcome.Unknown, await fixture.Adapter.WriteCredentialAsync(Key, Before, "", 2, default));
        Assert.AreEqual(LoginLifecycleWriteOutcome.Unknown, await fixture.Adapter.WriteCredentialAsync(Key, Before, " ", 2, default));
        Assert.AreEqual(LoginLifecycleWriteOutcome.Unknown, await fixture.Adapter.WriteCredentialAsync(default, Before, Opaque, 2, default));
        fixture.AssertCalls(10);
    }

    [TestMethod]
    public async Task CanonicalSingleVersionRequiredForBothConditionalAndObservedVersion()
    {
        using Fixture fixture = new();
        string[] refused = ["", " ", "*", " * ", "fictional-unquoted", "\"\"", "\"*\"", "W/\"*\"",
            " " + Before, Before + " ", Before + ", " + After, "W/\"fictional space\"", "w/\"fictional-weak\""];
        foreach (string version in refused)
        {
            Assert.AreEqual(LoginLifecycleWriteOutcome.Unknown, await fixture.Adapter.WriteCredentialAsync(Key, version, Opaque, 2, default));
        }
        fixture.AssertCalls(0);
        foreach (string version in refused)
        {
            var row = Row(Key); row["odata.etag"] = version;
            fixture.ExpectRead(nameof(Login), Key, () => Success(row, Before));
            Assert.AreEqual(LoginLifecycleReadOutcome.Unknown, (await fixture.Adapter.ReadLoginAsync(Key, default)).Outcome);
        }
        var strong = Row(Key); strong["odata.etag"] = "\"fictional-strong\"";
        fixture.ExpectRead(nameof(Login), Key, () => Success(strong));
        var observed = await fixture.Adapter.ReadLoginAsync(Key, default);
        Assert.AreEqual(LoginLifecycleReadOutcome.Present, observed.Outcome);
        Assert.AreEqual(strong["odata.etag"], observed.Snapshot!.Version);
        var invalidWinner = Row(Key); invalidWinner["odata.etag"] = Before + ", " + After;
        invalidWinner["Credentials"] = Opaque; invalidWinner["AttemptsLeft"] = 2;
        fixture.ExpectWrite(HttpStatusCode.NoContent, After);
        fixture.ExpectRead(nameof(Login), Key, () => Success(invalidWinner, After));
        Assert.AreEqual(LoginLifecycleWriteOutcome.Unknown, await fixture.Adapter.WriteCredentialAsync(Key, Before, Opaque, 2, default));
        fixture.AssertCalls(refused.Length + 3);
    }

    [TestMethod]
    public async Task OnlyExactNotCommittedStaleOutcomeIsRejectedAndNoWriteIsRepeated()
    {
        using Fixture fixture = new();
        fixture.ExpectWrite(HttpStatusCode.PreconditionFailed, error: "UpdateConditionNotSatisfied");
        Assert.AreEqual(LoginLifecycleWriteOutcome.Rejected, await fixture.Adapter.WriteCredentialAsync(Key, Before, Opaque, 2, default));
        fixture.ExpectWrite(HttpStatusCode.Conflict, error: "EntityAlreadyExists");
        Assert.AreEqual(LoginLifecycleWriteOutcome.Unknown, await fixture.Adapter.WriteCredentialAsync(Key, Before, Opaque, 2, default));
        fixture.ExpectWrite(HttpStatusCode.ServiceUnavailable, error: "ServerBusy");
        Assert.AreEqual(LoginLifecycleWriteOutcome.Unknown, await fixture.Adapter.WriteCredentialAsync(Key, Before, Opaque, 2, default));
        fixture.ExpectWrite(HttpStatusCode.NotFound, error: "EntityNotFound");
        Assert.AreEqual(LoginLifecycleWriteOutcome.Unknown, await fixture.Adapter.WriteCredentialAsync(Key, Before, Opaque, 2, default));
        fixture.AssertCalls(4);
    }

    [TestMethod]
    public async Task CancellationAndObservedFactoryDriftNeverBecomePositiveOutcome()
    {
        using Fixture fixture = new();
        fixture.ExpectRead(nameof(Login), Key, () =>
        {
            fixture.Single = false;
            return Failure(HttpStatusCode.NotFound, "EntityNotFound");
        });
        Assert.AreEqual(LoginLifecycleReadOutcome.Unknown, (await fixture.Adapter.ReadLoginAsync(Key, default)).Outcome);
        fixture.Single = true;
        fixture.ExpectWrite(HttpStatusCode.NoContent, After, during: () => fixture.Mode = false);
        Assert.AreEqual(LoginLifecycleWriteOutcome.Unknown, await fixture.Adapter.WriteCredentialAsync(Key, Before, Opaque, 2, default));
        fixture.Mode = true;
        using CancellationTokenSource cancellation = new();
        fixture.ExpectRead(nameof(Login), Key, () =>
        {
            cancellation.Cancel();
            return Success(Row(Key));
        });
        await Assert.ThrowsAsync<OperationCanceledException>(() => fixture.Adapter.ReadLoginAsync(Key, cancellation.Token));
        await Assert.ThrowsAsync<OperationCanceledException>(() => fixture.Adapter.WriteCredentialAsync(Key, Before, Opaque, 2, cancellation.Token));
        using CancellationTokenSource afterWrite = new();
        var winner = Row(Key); winner["odata.etag"] = After; winner["Credentials"] = Opaque; winner["AttemptsLeft"] = 2;
        fixture.ExpectWrite(HttpStatusCode.NoContent, After);
        fixture.ExpectRead(nameof(Login), Key, () => { afterWrite.Cancel(); return Success(winner); });
        await Assert.ThrowsAsync<OperationCanceledException>(() => fixture.Adapter.WriteCredentialAsync(Key, Before, Opaque, 2, afterWrite.Token));
        fixture.ExpectWrite(HttpStatusCode.PreconditionFailed, error: "UpdateConditionNotSatisfied", during: () => fixture.Mode = false);
        Assert.AreEqual(LoginLifecycleWriteOutcome.Unknown, await fixture.Adapter.WriteCredentialAsync(Key, Before, Opaque, 2, default));
        fixture.AssertCalls(6);
    }

    private static Dictionary<string, object> Row(DeliveredLoginKey key) => new()
    {
        ["odata.etag"] = Before, ["PartitionKey"] = key.Partition, ["RowKey"] = key.Row,
    };

    private static HttpResponseMessage Success(Dictionary<string, object> row, string? header = null)
    {
        HttpResponseMessage response = new(HttpStatusCode.OK) { Content = Json(row) };
        response.Headers.TryAddWithoutValidation("ETag", header ?? (string)row["odata.etag"]);
        return response;
    }

    private static StringContent Json(object body) =>
        new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");

    private static HttpResponseMessage Failure(HttpStatusCode status, string code)
    {
        HttpResponseMessage response = new(status)
        {
            Content = Json(new Dictionary<string, object> { ["odata.error"] = new { code, message = new { lang = "en", value = "fictional" } } }),
        };
        response.Headers.TryAddWithoutValidation("x-ms-error-code", code);
        return response;
    }

    private sealed class Fixture : IDisposable
    {
        internal bool Mode { get; set; } = true;
        internal bool Single { get; set; } = true;
        internal Mock<IAzureTableClientFactory> Factory { get; } = new(MockBehavior.Strict);
        internal ResponseHandler Handler { get; } = new();
        internal DeliveredLoginRepositoryOutcomeAdapter Adapter { get; }

        internal Fixture()
        {
            TableClientOptions options = new() { Transport = new HttpClientTransport(Handler) };
            options.Retry.MaxRetries = 0;
            // This inert literal is not a signed or usable credential. The SDK
            // requires a nonempty SAS argument even with an in-memory handler.
            // The handler is non-forwarding; no actual service or network.
            TableServiceClient storage = new(new Uri("https://fixture.invalid"), new AzureSasCredential("sig=fictional"), options);
            Factory.SetupGet(f => f.ReportSemanticFailures).Returns(() => Mode);
            Factory.SetupGet(f => f.GuaranteesSingleAttemptWrites).Returns(() => Single);
            Factory.Setup(f => f.CreateClientAsync(It.Is<IEnumerable<DatabasePermissions>>(p => p.SequenceEqual(new[] { DatabasePermissions.Query })),
                nameof(Login), Key.Partition, It.IsAny<CancellationToken>())).ReturnsAsync(storage);
            Factory.Setup(f => f.CreateClientAsync(It.Is<IEnumerable<DatabasePermissions>>(p => p.SequenceEqual(new[] { DatabasePermissions.Query })),
                nameof(User), User.BuildPartitionKey(FictionalUser), It.IsAny<CancellationToken>())).ReturnsAsync(storage);
            Factory.Setup(f => f.CreateClientAsync(It.Is<IEnumerable<DatabasePermissions>>(p => p.SequenceEqual(new[] { DatabasePermissions.Update })),
                nameof(Login), null, It.IsAny<CancellationToken>())).ReturnsAsync(storage);
            Adapter = new(Factory.Object);
        }

        internal void ExpectRead(string table, DeliveredLoginKey key, Func<HttpResponseMessage> response) =>
            Handler.Expect(async (request, token) =>
            {
                Assert.AreEqual(HttpMethod.Get, request.Method);
                AssertKey(request, table, key);
                Assert.IsNull(request.Headers.Authorization);
                Assert.IsNull(request.Content);
                await Task.CompletedTask;
                return response();
            });

        internal void ExpectWrite(HttpStatusCode status, string? version = null, string? error = null, Action? during = null) =>
            Handler.Expect(async (request, token) =>
            {
                Assert.AreEqual("PATCH", request.Method.Method);
                AssertKey(request, nameof(Login), Key);
                Assert.IsNull(request.Headers.Authorization);
                Assert.AreEqual(Before, request.Headers.GetValues("If-Match").Single());
                Assert.IsNotNull(request.Content);
                using JsonDocument body = JsonDocument.Parse(await request.Content.ReadAsStringAsync(token));
                CollectionAssert.AreEquivalent(SparseFields,
                    body.RootElement.EnumerateObject().Select(p => p.Name).ToArray());
                Assert.AreEqual(Key.Partition, body.RootElement.GetProperty("PartitionKey").GetString());
                Assert.AreEqual(Key.Row, body.RootElement.GetProperty("RowKey").GetString());
                Assert.AreEqual(Opaque, body.RootElement.GetProperty("Credentials").GetString());
                Assert.AreEqual(2, body.RootElement.GetProperty("AttemptsLeft").GetInt32());
                during?.Invoke();
                if (error is not null) return Failure(status, error);
                HttpResponseMessage response = new(status);
                if (version is not null) response.Headers.TryAddWithoutValidation("ETag", version);
                return response;
            });

        private static void AssertKey(HttpRequestMessage request, string table, DeliveredLoginKey key)
        {
            Assert.IsNotNull(request.RequestUri);
            Assert.AreEqual("fixture.invalid", request.RequestUri.Host);
            string path = Uri.UnescapeDataString(request.RequestUri.AbsolutePath);
            Assert.AreEqual($"/{table}(PartitionKey='{key.Partition}',RowKey='{key.Row}')", path);
        }

        internal void AssertCalls(int expected)
        {
            Assert.AreEqual(expected, Handler.Calls);
            Assert.AreEqual(expected, Handler.ValidatedCalls);
            Assert.IsFalse(Handler.Pending);
            Factory.Verify(f => f.CreateClientAsync(It.IsAny<IEnumerable<DatabasePermissions>>(),
                It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Exactly(expected));
        }

        public void Dispose() => Handler.Dispose();
    }

    private sealed class ResponseHandler : HttpMessageHandler
    {
        private readonly Queue<Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>> expected = new();
        internal int Calls { get; private set; }
        internal int ValidatedCalls { get; private set; }
        internal bool Pending => expected.Count != 0;
        internal void Expect(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> response) =>
            expected.Enqueue(response);
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Calls++;
            Assert.IsTrue(expected.TryDequeue(out var receipt), "Unexpected fictional SDK operation.");
            Assert.IsNotNull(receipt);
            HttpResponseMessage response = await receipt(request, token);
            ValidatedCalls++;
            return response;
        }
    }
}
