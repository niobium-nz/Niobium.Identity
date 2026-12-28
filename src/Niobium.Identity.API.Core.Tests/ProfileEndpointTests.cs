using System.Text;
using Azure.Data.Tables;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Niobium.Database.StorageTable;
using ProfileEndpoint = Niobium.Identity.API.Server.Profile;
using ProfileRow = System.Collections.Generic.Dictionary<string, object>;

namespace Niobium.Identity.API.Core.Tests
{
    public sealed partial class ProfileAuthorizationTests
    {
        [TestMethod]
        [DataRow("1.0")]
        [DataRow("2.0")]
        public async Task Multiple_clients_keep_independent_operations_and_roles_across_apps(string version)
        {
            using Fixture fixture = new();
            Guid clientB = Guid.NewGuid(), customer = Guid.NewGuid();
            string a = fixture.WorkloadToken(version), b = fixture.WorkloadToken(version, caller: clientB);
            ProfileWorkloadClient reader = fixture.Options.TrustedProfileClients[0];
            ProfileWorkloadClient writer = new() { ClientId = clientB, CanWrite = true };
            fixture.Options.TrustedProfileClients = [reader, writer];
            using var auth = fixture.CreateAuthorizor();
            async Task<bool> Allowed(string token, Guid app, ProfileOperation op = ProfileOperation.Read)
                => await auth.CheckPermissionAsync(token, app, customer, op, CancellationToken.None);

            string wrongRole = fixture.WorkloadToken(version, "required-role");
            Guid second = Guid.NewGuid();
            foreach (Guid app in new[] { fixture.ProfileTenant, second })
            {
                Assert.IsTrue(await Allowed(a, app));
                Assert.IsFalse(await Allowed(a, app, ProfileOperation.Write));
                Assert.IsFalse(await Allowed(wrongRole, app));
                Assert.IsFalse(await Allowed(b, app));
                Assert.IsTrue(await Allowed(b, app, ProfileOperation.Write));
            }

            fixture.Options.TrustedProfileClients = [writer];
            Assert.IsFalse(await Allowed(a, second));
            Assert.IsTrue(await Allowed(b, second, ProfileOperation.Write));

            // A repeated client must never combine permissions or weaken a role.
            fixture.Options.TrustedProfileClients = [reader, writer, new() { ClientId = reader.ClientId, CanWrite = true }];
            Assert.IsFalse(await Allowed(a, second));
            Assert.IsFalse(await Allowed(a, second, ProfileOperation.Write));
            Assert.IsFalse(await Allowed(b, second, ProfileOperation.Write));
        }

        private static HttpRequest Request(string token, string? json = null, string? condition = "*")
        {
            HttpRequest request = new DefaultHttpContext().Request;
            request.Headers.Authorization = $"Bearer {token}";
            if (json != null)
            {
                request.ContentType = "application/json";
                request.Body = new MemoryStream(Encoding.UTF8.GetBytes(json));
                if (condition != null)
                    request.Headers.IfNoneMatch = condition;
            }
            return request;
        }

        [TestMethod]
        public async Task Unauthorized_and_invalid_writes_never_reach_storage()
        {
            using Fixture fixture = new();
            using var auth = fixture.CreateAuthorizor();
            Mock<IAzureTableClientFactory> factory = new(MockBehavior.Strict);
            ProfileEndpoint endpoint = new(new ProfileRepository(factory.Object, NullLogger<CloudTableRepository<ProfileRow>>.Instance), auth);
            Guid app = fixture.ProfileTenant, row = fixture.User;
            string user = fixture.IdentityToken(app, row);
            const string data = """{"Name":"example"}""";
            foreach (string token in new[] { fixture.WorkloadToken("2.0"), fixture.IdentityToken(Guid.NewGuid(), row),
                fixture.IdentityToken(app, Guid.NewGuid()) })
            {
                var result = await endpoint.SetProfile(Request(token, data), app, row, CancellationToken.None);
                DefaultHttpContext context = new();
                await result.ExecuteResultAsync(new ActionContext { HttpContext = context });
                Assert.AreEqual(403, context.Response.StatusCode);
            }
            foreach (var input in new[] { Request(user, "{"), Request(user, "{}"), Request(user, """{"Name":{}}"""),
                Request(user, """{"Name":"A","ETag":"*"}"""), Request(user, """{"Name":"A","odata.etag":"*"}"""),
                Request(user, data, "tag"), Request(user, """{"Name":"A","name":"B"}"""),
                Request(user, """{"Name":"A","name":null}"""), Request(user, """{"Name":"A","Name":"A"}"""),
                Request(user, """{"Name":"A","PartitionKey":"ignored","partitionKey":null}"""),
                Request(user, """{"Name":"A","ETag":null,"etag":null}"""),
                Request(user, """{"Name":"A","odata.etag":null}"""),
                Request(user, """{"Name":"A","ETag":"*"}""", null) })
                Assert.IsInstanceOfType<BadRequestResult>(await endpoint.SetProfile(input, app, row, CancellationToken.None));

            HttpRequest conflicting = Request(user, data);
            conflicting.Headers.IfMatch = "*";
            Assert.IsInstanceOfType<BadRequestResult>(await endpoint.SetProfile(conflicting, app, row, CancellationToken.None));
            factory.VerifyNoOtherCalls();
        }

        [TestMethod]
        public async Task Missing_or_denied_get_never_reaches_storage_or_returns_absence()
        {
            using Fixture fixture = new();
            using var auth = fixture.CreateAuthorizor();
            Mock<IAzureTableClientFactory> factory = new(MockBehavior.Strict);
            ProfileEndpoint endpoint = new(new ProfileRepository(factory.Object,
                NullLogger<CloudTableRepository<ProfileRow>>.Instance), auth);
            Guid app = fixture.ProfileTenant, row = fixture.User;
            HttpRequest missingAuthorization = new DefaultHttpContext().Request;
            Assert.IsInstanceOfType<UnauthorizedResult>(await endpoint.GetProfile(
                missingAuthorization, app, row, CancellationToken.None));
            HttpRequest denied = Request(fixture.IdentityToken(app, Guid.NewGuid()));
            IActionResult result = await endpoint.GetProfile(denied, app, row, CancellationToken.None);
            await result.ExecuteResultAsync(new ActionContext { HttpContext = denied.HttpContext });
            Assert.AreEqual(403, denied.HttpContext.Response.StatusCode);

            foreach (HttpRequest request in new[] { missingAuthorization, denied })
            {
                Assert.AreEqual("no-store", request.HttpContext.Response.Headers.CacheControl.ToString());
                Assert.IsFalse(request.HttpContext.Response.Headers.ContainsKey("Niobium-Profile"));
            }
            factory.VerifyNoOtherCalls();
        }

        [TestMethod]
        public async Task Missing_table_is_unavailable_and_never_indicates_a_missing_profile()
        {
            if (Environment.GetEnvironmentVariable("IDENTITY_AZURITE") != "true")
                Assert.Inconclusive("Run with IDENTITY_AZURITE=true and Azurite on loopback.");

            using Fixture fixture = new();
            using var auth = fixture.CreateAuthorizor();
            TableServiceClient storage = new("UseDevelopmentStorage=true");
            string absent = $"Missing{Guid.NewGuid():N}";
            Mock<IAzureTableClientFactory> factory = new();
            factory.Setup(f => f.CreateClientAsync(It.IsAny<IEnumerable<DatabasePermissions>>(), absent,
                fixture.ProfileTenant.ToString("D"), It.IsAny<CancellationToken>())).ReturnsAsync(storage);
            var repo = new ProfileRepository(factory.Object, NullLogger<CloudTableRepository<ProfileRow>>.Instance)
                { TableName = absent };
            ProfileEndpoint endpoint = new(repo, auth);
            HttpRequest request = Request(fixture.WorkloadToken("2.0"));
            IActionResult result = await endpoint.GetProfile(request, fixture.ProfileTenant, fixture.User, CancellationToken.None);
            Assert.AreEqual(503, ((StatusCodeResult)result).StatusCode);
            Assert.IsFalse(request.HttpContext.Response.Headers.ContainsKey("Niobium-Profile"));
            Assert.AreEqual("no-store", request.HttpContext.Response.Headers.CacheControl.ToString());
        }

        // Only the explicitly enabled disposable loopback tests choose the
        // semantic option; the registered application remains unchanged.
        private static TableServiceClient CreateProfileTestStorage(bool semantic)
        {
            TableClientOptions options = new();
            if (semantic)
                options.Retry.MaxRetries = 0;
            TableServiceClient storage = new("UseDevelopmentStorage=true", options);
            if (!storage.Uri.IsLoopback || storage.Uri.Port != 10002 || storage.Uri.Scheme != Uri.UriSchemeHttp)
                throw new InvalidOperationException("Only the documented loopback Table emulator is allowed.");
            return storage;
        }

        private static Mock<IAzureTableClientFactory> CreateProfileTestFactory(bool semantic)
        {
            Mock<IAzureTableClientFactory> factory = new();
            factory.SetupGet(f => f.ReportSemanticFailures).Returns(semantic);
            // Explicit semantic mode uses a zero-retry SDK client above. The
            // legacy baseline keeps its ordinary SDK retry defaults.
            factory.SetupGet(f => f.GuaranteesSingleAttemptWrites).Returns(semantic);
            return factory;
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public async Task Historical_spelling_is_preserved_and_ambiguous_rows_refuse_both_operations(bool semantic)
        {
            if (Environment.GetEnvironmentVariable("IDENTITY_AZURITE") != "true")
                Assert.Inconclusive("Run with IDENTITY_AZURITE=true and Azurite on loopback.");

            TableServiceClient storage = CreateProfileTestStorage(semantic);
            string table = $"ProfileSpelling{Guid.NewGuid():N}";
            await storage.CreateTableAsync(table);
            try
            {
                using Fixture fixture = new();
                fixture.Options.TrustedProfileClients[0].CanWrite = true;
                Guid writerClient = Guid.NewGuid();
                fixture.Options.TrustedProfileClients = [fixture.Options.TrustedProfileClients[0], new() { ClientId = writerClient, CanWrite = true }];
                using var auth = fixture.CreateAuthorizor();
                Guid app = fixture.ProfileTenant;
                string reader = fixture.WorkloadToken("2.0"), writer = fixture.WorkloadToken("2.0", caller: writerClient);
                Mock<IAzureTableClientFactory> factory = CreateProfileTestFactory(semantic);
                factory.Setup(f => f.CreateClientAsync(It.IsAny<IEnumerable<DatabasePermissions>>(), table,
                    It.IsAny<string?>(), It.IsAny<CancellationToken>())).ReturnsAsync(storage);
                ProfileEndpoint endpoint = new(new ProfileRepository(factory.Object, NullLogger<CloudTableRepository<ProfileRow>>.Instance)
                    { TableName = table }, auth);
                TableClient raw = storage.GetTableClient(table);
                async Task<int> Write(Guid row, string json, string? condition = null, string? token = null)
                    => ((StatusCodeResult)await endpoint.SetProfile(Request(token ?? reader, json, condition), app, row, CancellationToken.None)).StatusCode;
                async Task<TableEntity> ReadRaw(Guid row) => (await raw.GetEntityAsync<TableEntity>(app.ToString("D"), row.ToString("D"))).Value;

                Guid pascal = Guid.NewGuid(), camel = Guid.NewGuid(), ambiguous = Guid.NewGuid();
                Assert.AreEqual(201, await Write(pascal, """{"LegalName":"old","Active":true}""", "*"));
                Assert.AreEqual(201, await Write(camel, """{"legalName":"old","active":true}""", "*"));
                TableEntity before = await ReadRaw(pascal);
                string oldTag = before.ETag.ToString();
                Assert.AreEqual(200, await Write(pascal, """{"legalName":"new"}""", token: writer));
                TableEntity afterPascal = await ReadRaw(pascal);
                Assert.AreEqual("new", afterPascal["LegalName"]);
                Assert.IsFalse(afterPascal.ContainsKey("legalName"));
                Assert.AreEqual(true, afterPascal["Active"]);
                Assert.AreEqual(412, await Write(pascal, System.Text.Json.JsonSerializer.Serialize(new { ETag = oldTag, legalName = "stale" })));
                Assert.AreEqual("new", (await ReadRaw(pascal))["LegalName"]);

                Assert.AreEqual(200, await Write(camel, """{"LegalName":"new"}"""));
                TableEntity afterCamel = await ReadRaw(camel);
                Assert.AreEqual("new", afterCamel["legalName"]);
                Assert.IsFalse(afterCamel.ContainsKey("LegalName"));
                Assert.AreEqual(true, afterCamel["active"]);

                // A write-only caller's internal authority lookup did not grant it GET.
                IActionResult denied = await endpoint.GetProfile(Request(writer), app, pascal, CancellationToken.None);
                DefaultHttpContext deniedContext = new();
                await denied.ExecuteResultAsync(new ActionContext { HttpContext = deniedContext });
                Assert.AreEqual(403, deniedContext.Response.StatusCode);
                HttpRequest valid = Request(reader);
                var normal = (OkObjectResult)await endpoint.GetProfile(valid, app, pascal, CancellationToken.None);
                Assert.AreEqual("new", ((ProfileRow)normal.Value!)["LegalName"]);
                Assert.AreEqual("no-store", valid.HttpContext.Response.Headers.CacheControl.ToString());
                Assert.IsFalse(valid.HttpContext.Response.Headers.ContainsKey("Niobium-Profile"));

                // Only artificial local rows are created directly to model earlier duplicate storage.
                await raw.AddEntityAsync(new TableEntity(app.ToString("D"), ambiguous.ToString("D"))
                {
                    ["LegalName"] = "old-first", ["legalName"] = "old-second", ["Active"] = true,
                });
                TableEntity oldAmbiguous = await ReadRaw(ambiguous);
                HttpRequest invalid = Request(reader);
                Assert.IsInstanceOfType<ConflictResult>(await endpoint.GetProfile(invalid, app, ambiguous, CancellationToken.None));
                Assert.IsFalse(invalid.HttpContext.Response.Headers.ContainsKey("Niobium-Profile"));
                Assert.AreEqual("no-store", invalid.HttpContext.Response.Headers.CacheControl.ToString());
                Assert.AreEqual(409, await Write(ambiguous, """{"LegalName":"new"}"""));
                TableEntity unchanged = await ReadRaw(ambiguous);
                Assert.AreEqual(oldAmbiguous.ETag, unchanged.ETag);
                Assert.AreEqual("old-first", unchanged["LegalName"]);
                Assert.AreEqual("old-second", unchanged["legalName"]);
                Assert.AreEqual(true, unchanged["Active"]);
            }
            finally { await storage.DeleteTableAsync(table); }
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public async Task Concurrent_unconditional_logical_field_merges_use_the_same_observed_ETag_and_one_wins(bool semantic)
        {
            if (Environment.GetEnvironmentVariable("IDENTITY_AZURITE") != "true")
                Assert.Inconclusive("Run with IDENTITY_AZURITE=true and Azurite on loopback.");

            TableServiceClient storage = CreateProfileTestStorage(semantic);
            string table = $"ProfileConcurrent{Guid.NewGuid():N}";
            await storage.CreateTableAsync(table);
            try
            {
                using Fixture fixture = new();
                fixture.Options.TrustedProfileClients[0].CanWrite = true;
                using var auth = fixture.CreateAuthorizor();
                Guid app = fixture.ProfileTenant, row = fixture.User;
                string token = fixture.WorkloadToken("2.0");
                Mock<IAzureTableClientFactory> factory = CreateProfileTestFactory(semantic);
                factory.Setup(f => f.CreateClientAsync(It.IsAny<IEnumerable<DatabasePermissions>>(), table,
                    It.IsAny<string?>(), It.IsAny<CancellationToken>())).ReturnsAsync(storage);
                ProfileEndpoint endpoint = new(new ProfileRepository(factory.Object, NullLogger<CloudTableRepository<ProfileRow>>.Instance)
                    { TableName = table }, auth);
                async Task<int> Write(string json, string? condition = null)
                    => ((StatusCodeResult)await endpoint.SetProfile(Request(token, json, condition), app, row, CancellationToken.None)).StatusCode;
                Assert.AreEqual(201, await Write("""{"Name":"same"}""", "*"));

                // Hold only the synthetic provider's two update-client requests. Both writes
                // have already read the old exact row before either conditional mutation begins.
                TaskCompletionSource barrier = new(TaskCreationOptions.RunContinuationsAsynchronously);
                int arrivals = 0;
                factory.Setup(f => f.CreateClientAsync(It.Is<IEnumerable<DatabasePermissions>>(permissions => permissions.Contains(DatabasePermissions.Update)),
                    table, It.IsAny<string?>(), It.IsAny<CancellationToken>()))
                    .Returns(async (IEnumerable<DatabasePermissions> _, string __, string? ___, CancellationToken ct) =>
                    {
                        if (Interlocked.Increment(ref arrivals) == 2)
                            barrier.TrySetResult();
                        await barrier.Task.WaitAsync(TimeSpan.FromSeconds(10), ct);
                        return storage;
                    });
                int[] statuses = await Task.WhenAll(Write("""{"NewField":"first"}"""), Write("""{"newField":"second"}"""));
                Assert.AreEqual(2, arrivals);
                CollectionAssert.AreEquivalent(new[] { 200, 412 }, statuses);
                TableEntity stored = (await storage.GetTableClient(table).GetEntityAsync<TableEntity>(app.ToString("D"), row.ToString("D"))).Value;
                Assert.AreEqual("same", stored["Name"]);
                Assert.AreEqual(1, stored.Keys.Count(name => name.Equals("NewField", StringComparison.OrdinalIgnoreCase)));
                Assert.AreEqual(statuses[0] == 200 ? "first" : "second", stored[statuses[0] == 200 ? "NewField" : "newField"]);
            }
            finally { await storage.DeleteTableAsync(table); }
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public async Task First_write_is_atomic_per_app_and_existing_merges_keep_their_ETag(bool semantic)
        {
            if (Environment.GetEnvironmentVariable("IDENTITY_AZURITE") != "true")
                Assert.Inconclusive("Run with IDENTITY_AZURITE=true and Azurite on loopback.");

            TableServiceClient storage = CreateProfileTestStorage(semantic);
            string table = $"ProfileTest{Guid.NewGuid():N}";
            await storage.CreateTableAsync(table);
            try
            {
                using Fixture fixture = new();
                Guid row = Guid.NewGuid(), app = fixture.ProfileTenant, second = Guid.NewGuid();
                Guid clientB = Guid.NewGuid();
                fixture.Options.TrustedProfileClients[0].CanWrite = true;
                fixture.Options.TrustedProfileClients = [fixture.Options.TrustedProfileClients[0],
                    new() { ClientId = clientB, CanRead = true, CanWrite = true }];
                using var auth = fixture.CreateAuthorizor();
                string workload = fixture.WorkloadToken("2.0"), other = fixture.WorkloadToken("1.0", caller: clientB);
                Mock<IAzureTableClientFactory> factory = CreateProfileTestFactory(semantic);
                factory.Setup(f => f.CreateClientAsync(It.IsAny<IEnumerable<DatabasePermissions>>(), table,
                    It.IsAny<string?>(), It.IsAny<CancellationToken>())).ReturnsAsync(storage);
                var repo = new ProfileRepository(factory.Object, NullLogger<CloudTableRepository<ProfileRow>>.Instance)
                    { TableName = table };
                ProfileEndpoint endpoint = new(repo, auth);
                async Task<ProfileRow> Read(string token, Guid partition)
                {
                    var response = (OkObjectResult)await endpoint.GetProfile(Request(token), partition, row, CancellationToken.None);
                    return (ProfileRow)response.Value!;
                }
                async Task<int> Write(string token, Guid partition, string json, string? condition = "*")
                {
                    var result = await endpoint.SetProfile(Request(token, json, condition), partition, row, CancellationToken.None);
                    return ((StatusCodeResult)result).StatusCode;
                }

                var missing = Request(workload);
                Assert.IsInstanceOfType<NotFoundResult>(await endpoint.GetProfile(missing, app, row, CancellationToken.None));
                Assert.IsFalse(missing.HttpContext.Response.Headers.ContainsKey("Niobium-Profile"));
                Assert.AreEqual("no-store", missing.HttpContext.Response.Headers.CacheControl.ToString());
                factory.Verify(f => f.CreateClientAsync(It.IsAny<IEnumerable<DatabasePermissions>>(), table,
                    app.ToString("D"), It.IsAny<CancellationToken>()), Times.Once);
                const string original = """{"Name":"original","PartitionKey":"ignored","rowKey":"ignored","Active":true}""";
                const string retry = """{"Name":"retry","Active":true}""";
                Assert.AreEqual(404, await Write(workload, app, original, null));
                int[] results = await Task.WhenAll(Write(workload, app, original), Write(workload, app, retry));
                CollectionAssert.AreEquivalent(new[] { 201, 412 }, results);
                Assert.AreEqual(412, await Write(workload, app, """{"Name":"replacement"}"""));
                Assert.AreEqual(201, await Write(other, second, """{"Name":"other"}"""));
                ProfileRow stored = await Read(workload, app);
                Assert.AreEqual(results[0] == 201 ? "original" : "retry", stored["Name"]);
                Assert.AreEqual(app.ToString(), stored["PartitionKey"]);
                Assert.AreEqual(row.ToString(), stored["RowKey"]);
                Assert.AreEqual("other", (await Read(other, second))["Name"]);

                // Both services are trusted. The same row key still identifies different records per app.
                Assert.AreEqual(stored["Name"], (await Read(other, app))["Name"]);
                Assert.AreEqual("other", (await Read(workload, second))["Name"]);

                string update = System.Text.Json.JsonSerializer.Serialize(new { ETag = stored["ETag"], Name = "updated" });
                Assert.AreEqual(200, await Write(other, app, update, null));
                Assert.AreEqual(412, await Write(workload, app, update, null));
                Assert.AreEqual(true, (await Read(workload, app))["Active"]);
                Assert.AreEqual(200, await Write(workload, app, """{"Name":"merge"}""", null));
                Assert.AreEqual("merge", (await Read(workload, app))["Name"]);
                Assert.AreEqual("other", (await Read(other, second))["Name"]);
                string owner = fixture.IdentityToken(app, fixture.User);
                var ownCreate = await endpoint.SetProfile(Request(owner, original), app, fixture.User, CancellationToken.None);
                Assert.AreEqual(201, ((StatusCodeResult)ownCreate).StatusCode);
            }
            finally
            {
                await storage.DeleteTableAsync(table);
            }
        }
    }
}
