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
        public async Task Grants_match_client_application_operation_and_role_independently(string version)
        {
            using Fixture fixture = new();
            Guid first = fixture.ProfileTenant, second = Guid.NewGuid(), other = Guid.NewGuid(), clientB = Guid.NewGuid();
            Guid customer = Guid.NewGuid();
            string a = fixture.WorkloadToken(version), b = fixture.WorkloadToken(version, caller: clientB);
            ProfileWorkloadClient readFirst = fixture.Options.ProfileWorkloadClients[0];
            ProfileWorkloadClient writeSecond = new() { ClientId = fixture.Client, ProfileTenants = [second], CanWrite = true };
            ProfileWorkloadClient readOther = new() { ClientId = clientB, ProfileTenants = [other], CanRead = true };
            fixture.Options.ProfileWorkloadClients = [readFirst, writeSecond, readOther];
            using var auth = fixture.CreateAuthorizor();
            async Task<bool> Allowed(string token, Guid app, ProfileOperation op = ProfileOperation.Read)
                => await auth.CheckPermissionAsync(token, app, customer, op, CancellationToken.None);

            Assert.IsTrue(await Allowed(a, first));
            Assert.IsFalse(await Allowed(a, first, ProfileOperation.Write));
            Assert.IsFalse(await Allowed(a, second));
            Assert.IsTrue(await Allowed(a, second, ProfileOperation.Write));
            Assert.IsFalse(await Allowed(a, other));
            Assert.IsTrue(await Allowed(b, other));
            Assert.IsFalse(await Allowed(b, other, ProfileOperation.Write));
            Assert.IsFalse(await Allowed(b, first));
            Assert.IsFalse(await Allowed(b, second, ProfileOperation.Write));
            Assert.IsFalse(await Allowed(fixture.WorkloadToken(version, "required-role"), first));
            Assert.IsFalse(await Allowed(a, Guid.NewGuid(), ProfileOperation.Write));
            fixture.Options.ProfileWorkloadClients = [writeSecond, readOther];
            Assert.IsFalse(await Allowed(a, first));
            Assert.IsTrue(await Allowed(a, second, ProfileOperation.Write));
            Assert.IsTrue(await Allowed(b, other));

            // Overlapping app lists are ambiguous even if permissions differ.
            readFirst.ProfileTenants = [first, second];
            fixture.Options.ProfileWorkloadClients = [readFirst, writeSecond, readOther];
            Assert.IsFalse(await Allowed(a, second, ProfileOperation.Write));
            Assert.IsFalse(await Allowed(b, other));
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
                Request(user, data, "tag"), Request(user, """{"Name":"A","name":"B"}""") })
                Assert.IsInstanceOfType<BadRequestResult>(await endpoint.SetProfile(input, app, row, CancellationToken.None));

            HttpRequest conflicting = Request(user, data);
            conflicting.Headers.IfMatch = "*";
            Assert.IsInstanceOfType<BadRequestResult>(await endpoint.SetProfile(conflicting, app, row, CancellationToken.None));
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
        }

        [TestMethod]
        public async Task First_write_is_atomic_per_app_and_existing_merges_keep_their_ETag()
        {
            if (Environment.GetEnvironmentVariable("IDENTITY_AZURITE") != "true")
                Assert.Inconclusive("Run with IDENTITY_AZURITE=true and Azurite on loopback.");

            TableServiceClient storage = new("UseDevelopmentStorage=true");
            string table = $"ProfileTest{Guid.NewGuid():N}";
            await storage.CreateTableAsync(table);
            try
            {
                using Fixture fixture = new();
                Guid row = Guid.NewGuid(), app = fixture.ProfileTenant, second = Guid.NewGuid();
                Guid clientB = Guid.NewGuid();
                fixture.Options.ProfileWorkloadClients[0].CanWrite = true;
                fixture.Options.ProfileWorkloadClients = [fixture.Options.ProfileWorkloadClients[0],
                    new() { ClientId = clientB, ProfileTenants = [second], CanRead = true, CanWrite = true }];
                using var auth = fixture.CreateAuthorizor();
                string workload = fixture.WorkloadToken("2.0"), other = fixture.WorkloadToken("1.0", caller: clientB);
                Mock<IAzureTableClientFactory> factory = new();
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
                Assert.AreEqual("missing", missing.HttpContext.Response.Headers["Niobium-Profile"].ToString());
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

                string update = System.Text.Json.JsonSerializer.Serialize(new { ETag = stored["ETag"], Name = "updated" });
                Assert.AreEqual(200, await Write(workload, app, update, null));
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
