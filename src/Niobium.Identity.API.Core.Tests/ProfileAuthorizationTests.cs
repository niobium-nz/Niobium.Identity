using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Security.Cryptography;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Niobium.Platform.Identity;

namespace Niobium.Identity.API.Core.Tests
{
    [TestClass]
    public sealed partial class ProfileAuthorizationTests
    {
        [TestMethod]
        [DataRow("1.0")]
        [DataRow("2.0")]
        public async Task Trusted_reader_can_read_any_app_but_cannot_write(string version)
        {
            using Fixture fixture = new();
            using ProfileServiceAuthorizor authorizor = fixture.CreateAuthorizor();
            string token = fixture.WorkloadToken(version);
            Assert.IsTrue(await authorizor.CheckPermissionAsync(token, fixture.ProfileTenant, fixture.User, ProfileOperation.Read, CancellationToken.None));
            Assert.IsTrue(await authorizor.CheckPermissionAsync(token, fixture.ProfileTenant, fixture.User, ProfileOperation.Read, CancellationToken.None));
            Assert.IsTrue(await authorizor.CheckPermissionAsync(token, Guid.NewGuid(), fixture.User, ProfileOperation.Read, CancellationToken.None));
            Assert.IsFalse(await authorizor.CheckPermissionAsync(token, fixture.ProfileTenant, fixture.User, ProfileOperation.Write, CancellationToken.None));
            Assert.IsFalse(fixture.Handler.SawAuthorization);
            Assert.AreEqual(2, fixture.Handler.RequestCount);
        }

        [TestMethod]
        [DataRow("1.0")]
        [DataRow("2.0")]
        public async Task Roleless_token_requires_a_trusted_client_on_every_app_when_no_role_is_configured(string version)
        {
            using Fixture fixture = new();
            ProfileWorkloadClient grant = fixture.Options.TrustedProfileClients[0];
            grant.RequiredRole = null;
            grant.CanWrite = true;
            using ProfileServiceAuthorizor authorizor = fixture.CreateAuthorizor();
            string caller = fixture.WorkloadToken(version, "roleless");
            string other = fixture.WorkloadToken(version, "roleless", Guid.NewGuid());
            Guid anotherApp = Guid.NewGuid();

            foreach (ProfileOperation operation in new[] { ProfileOperation.Read, ProfileOperation.Write })
            {
                Assert.IsTrue(await authorizor.CheckPermissionAsync(caller, fixture.ProfileTenant, fixture.User, operation, CancellationToken.None));
                Assert.IsFalse(await authorizor.CheckPermissionAsync(other, fixture.ProfileTenant, fixture.User, operation, CancellationToken.None));
                Assert.IsTrue(await authorizor.CheckPermissionAsync(caller, anotherApp, fixture.User, operation, CancellationToken.None));
                Assert.IsFalse(await authorizor.CheckPermissionAsync(other, anotherApp, fixture.User, operation, CancellationToken.None));
            }
        }

        [TestMethod]
        public async Task Same_resource_and_directory_do_not_authorize_a_different_environments_caller()
        {
            using Fixture fixture = new();
            string token = fixture.WorkloadToken("2.0");
            using (var sameTier = fixture.CreateAuthorizor())
                Assert.IsTrue(await sameTier.CheckPermissionAsync(token, fixture.ProfileTenant, fixture.User, ProfileOperation.Read, CancellationToken.None));

            // Simulate the other deployment: same resource, directory, keys and partition, independently owned caller ACL.
            fixture.Options.TrustedProfileClients[0].ClientId = Guid.NewGuid();
            using var otherTier = fixture.CreateAuthorizor();
            Assert.IsFalse(await otherTier.CheckPermissionAsync(token, fixture.ProfileTenant, fixture.User, ProfileOperation.Read, CancellationToken.None));
        }

        [TestMethod]
        [DataRow("unknown-client")]
        [DataRow("delegated")]
        [DataRow("missing-idtyp")]
        [DataRow("duplicate-client")]
        [DataRow("tenant")]
        [DataRow("issuer")]
        [DataRow("audience")]
        [DataRow("multi-audience")]
        [DataRow("version")]
        [DataRow("expired")]
        [DataRow("future")]
        [DataRow("signature")]
        [DataRow("algorithm")]
        [DataRow("required-role")]
        [DataRow("roleless")]
        public async Task Invalid_or_unauthorized_workloads_are_denied(string variant)
        {
            using Fixture fixture = new();
            using ProfileServiceAuthorizor authorizor = fixture.CreateAuthorizor();
            string token = fixture.WorkloadToken("2.0", variant);
            Assert.IsFalse(await authorizor.CheckPermissionAsync(token, fixture.ProfileTenant, fixture.User, ProfileOperation.Read, CancellationToken.None));
            Assert.IsFalse(fixture.Handler.SawAuthorization);
        }

        [TestMethod]
        public async Task Write_requires_an_explicit_write_grant()
        {
            using Fixture fixture = new();
            fixture.Options.TrustedProfileClients[0].CanWrite = true;
            using ProfileServiceAuthorizor authorizor = fixture.CreateAuthorizor();
            Assert.IsTrue(await authorizor.CheckPermissionAsync(fixture.WorkloadToken("2.0"), fixture.ProfileTenant,
                fixture.User, ProfileOperation.Write, CancellationToken.None));
        }

        [TestMethod]
        [DataRow("empty")]
        [DataRow("duplicate")]
        [DataRow("empty-client")]
        [DataRow("no-permission")]
        [DataRow("no-directory")]
        public async Task Missing_or_ambiguous_policy_fails_closed(string variant)
        {
            using Fixture fixture = new();
            switch (variant)
            {
                case "empty": fixture.Options.TrustedProfileClients = []; break;
                case "duplicate": fixture.Options.TrustedProfileClients = [fixture.Options.TrustedProfileClients[0], fixture.Options.TrustedProfileClients[0]]; break;
                case "empty-client": fixture.Options.TrustedProfileClients[0].ClientId = Guid.Empty; break;
                case "no-permission": fixture.Options.TrustedProfileClients[0].CanRead = false; break;
                case "no-directory": fixture.Options.TenantID = null; break;
            }
            using ProfileServiceAuthorizor authorizor = fixture.CreateAuthorizor();
            Assert.IsFalse(await authorizor.CheckPermissionAsync(fixture.WorkloadToken("2.0"), fixture.ProfileTenant,
                fixture.User, ProfileOperation.Read, CancellationToken.None));
            Assert.AreEqual(0, fixture.Handler.RequestCount);
        }

        [TestMethod]
        public async Task Identity_assertion_requires_exact_application_audience_and_profile_owner()
        {
            using Fixture fixture = new();
            using ProfileServiceAuthorizor authorizor = fixture.CreateAuthorizor();
            string token = fixture.IdentityToken(fixture.ProfileTenant, fixture.User);
            Assert.IsTrue(await authorizor.CheckPermissionAsync(token, fixture.ProfileTenant, fixture.User, ProfileOperation.Read, CancellationToken.None));
            Assert.IsTrue(await authorizor.CheckPermissionAsync(token, fixture.ProfileTenant, fixture.User, ProfileOperation.Write, CancellationToken.None));
            Assert.IsFalse(await authorizor.CheckPermissionAsync(token, Guid.NewGuid(), fixture.User, ProfileOperation.Read, CancellationToken.None));
            Assert.IsFalse(await authorizor.CheckPermissionAsync(token, fixture.ProfileTenant, Guid.NewGuid(), ProfileOperation.Read, CancellationToken.None));
        }

        [TestMethod]
        public async Task Service_user_token_is_not_a_Profile_credential()
        {
            using Fixture fixture = new();
            using ProfileServiceAuthorizor authorizor = fixture.CreateAuthorizor();
            string token = new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
            {
                Issuer = "https://consumer.example.invalid",
                Audience = "https://consumer.example.invalid/api",
                Expires = DateTime.UtcNow.AddMinutes(5),
                Claims = new Dictionary<string, object>
                {
                    [ClaimTypes.Sid] = fixture.User.ToString(),
                    [ClaimTypes.GroupSid] = fixture.ProfileTenant.ToString(),
                },
                SigningCredentials = new SigningCredentials(new SymmetricSecurityKey(new byte[64]), SecurityAlgorithms.HmacSha256),
            });
            Assert.IsFalse(await authorizor.CheckPermissionAsync(token, fixture.ProfileTenant, fixture.User, ProfileOperation.Read, CancellationToken.None));
            Assert.IsFalse(fixture.Handler.SawAuthorization);
        }

        [TestMethod]
        public async Task Empty_route_identifiers_and_cancelled_requests_are_rejected()
        {
            using Fixture fixture = new();
            using ProfileServiceAuthorizor authorizor = fixture.CreateAuthorizor();
            string token = fixture.WorkloadToken("2.0");
            Assert.IsFalse(await authorizor.CheckPermissionAsync(token, Guid.Empty, fixture.User, ProfileOperation.Read, CancellationToken.None));
            Assert.IsFalse(await authorizor.CheckPermissionAsync(token, fixture.ProfileTenant, Guid.Empty, ProfileOperation.Read, CancellationToken.None));
            Assert.IsFalse(await authorizor.CheckPermissionAsync(token, fixture.ProfileTenant, fixture.User, (ProfileOperation)42, CancellationToken.None));
            await Assert.ThrowsExactlyAsync<OperationCanceledException>(async () =>
                await authorizor.CheckPermissionAsync(token, fixture.ProfileTenant, fixture.User, ProfileOperation.Read, new CancellationToken(true)));
        }

        private sealed class Fixture : IDisposable
        {
            private readonly RSA identity = RSA.Create(2048);
            private readonly RSA entra = RSA.Create(2048);
            public Guid Directory { get; } = Guid.NewGuid();
            public Guid Resource { get; } = Guid.NewGuid();
            public Guid Client { get; } = Guid.NewGuid();
            public Guid ProfileTenant { get; } = Guid.NewGuid();
            public Guid User { get; } = Guid.NewGuid();
            public IdentityAPIOptions Options { get; }
            public MetadataHandler Handler { get; }

            public Fixture()
            {
                this.Options = new IdentityAPIOptions
                {
                    TenantID = this.Directory,
                    ApplicationID = this.Resource,
                    TrustedProfileClients = [new ProfileWorkloadClient
                    {
                        ClientId = this.Client,
                        CanRead = true,
                        RequiredRole = "Profile.Read",
                    }],
                };
                this.Handler = new MetadataHandler(this.Directory, this.entra.ExportParameters(false));
            }

            public ProfileServiceAuthorizor CreateAuthorizor() => new(
                new PrincipalParser(Microsoft.Extensions.Options.Options.Create(new IdentityServiceOptions
                {
                    IDTokenIssuer = "https://identity.example.invalid",
                    IDTokenPublicKey = this.identity.ExportSubjectPublicKeyInfoPem(),
                })),
                new ClientFactory(this.Handler),
                Microsoft.Extensions.Options.Options.Create(this.Options),
                NullLogger<Niobium.Platform.Identity.Profile>.Instance);

            public string IdentityToken(Guid app, Guid user) => new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
            {
                Issuer = "https://identity.example.invalid",
                Audience = app.ToString("D"),
                Expires = DateTime.UtcNow.AddMinutes(5),
                Claims = new Dictionary<string, object> { [ClaimTypes.Sid] = user.ToString(), [ClaimTypes.GroupSid] = app.ToString() },
                SigningCredentials = new SigningCredentials(new RsaSecurityKey(this.identity.ExportParameters(true)) { KeyId = "0" }, SecurityAlgorithms.RsaSha256),
            });

            public string WorkloadToken(string version, string variant = "valid", Guid? caller = null)
            {
                DateTime now = DateTime.UtcNow;
                Dictionary<string, object> claims = new()
                {
                    ["idtyp"] = "app",
                    ["tid"] = variant == "tenant" ? Guid.NewGuid().ToString() : this.Directory.ToString(),
                    ["ver"] = variant == "version" ? "unknown" : version,
                    [version == "1.0" ? "appid" : "azp"] = variant == "unknown-client" ? Guid.NewGuid().ToString() : (caller ?? this.Client).ToString(),
                    ["roles"] = new[] { variant == "required-role" ? "Unrelated.Role" : "Profile.Read" },
                };
                if (variant == "roleless") claims.Remove("roles");
                if (variant == "delegated") claims["scp"] = "Profile.Read";
                if (variant == "missing-idtyp") claims.Remove("idtyp");
                if (variant == "duplicate-client") claims["azp"] = new[] { this.Client.ToString(), Guid.NewGuid().ToString() };
                if (variant == "multi-audience") claims["aud"] = new[] { this.Resource.ToString(), "https://other.example.invalid" };
                using RSA other = RSA.Create(2048);
                return new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
                {
                    Issuer = variant == "issuer" ? "https://other.example.invalid" : version == "1.0"
                        ? $"https://sts.windows.net/{this.Directory:D}/" : $"https://login.microsoftonline.com/{this.Directory:D}/v2.0",
                    Audience = variant == "multi-audience" ? null : variant == "audience" ? "https://other.example.invalid"
                        : version == "1.0" ? $"api://{this.Resource:D}" : this.Resource.ToString("D"),
                    IssuedAt = now.AddHours(-1),
                    NotBefore = variant == "future" ? now.AddMinutes(10) : now.AddHours(-1),
                    Expires = variant == "expired" ? now.AddMinutes(-10) : now.AddHours(1),
                    Claims = claims,
                    SigningCredentials = new SigningCredentials(new RsaSecurityKey((variant == "signature" ? other : this.entra).ExportParameters(true)) { KeyId = "entra-test" },
                        variant == "algorithm" ? SecurityAlgorithms.RsaSha384 : SecurityAlgorithms.RsaSha256),
                });
            }

            public void Dispose()
            {
                this.identity.Dispose();
                this.entra.Dispose();
                this.Handler.Dispose();
            }
        }

        private sealed class ClientFactory(HttpMessageHandler handler) : IHttpClientFactory
        {
            public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
        }

        private sealed class MetadataHandler(Guid tenant, RSAParameters key) : HttpMessageHandler
        {
            public bool SawAuthorization { get; private set; }
            public int RequestCount { get; private set; }

            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                this.RequestCount++;
                this.SawAuthorization |= request.Headers.Authorization != null;
                Assert.AreEqual("login.microsoftonline.com", request.RequestUri!.Host);
                object body = request.RequestUri.AbsolutePath.EndsWith("openid-configuration", StringComparison.Ordinal)
                    ? new { issuer = $"https://login.microsoftonline.com/{tenant:D}/v2.0", jwks_uri = $"https://login.microsoftonline.com/{tenant:D}/keys" }
                    : new { keys = new[] { new { kty = "RSA", use = "sig", kid = "entra-test", n = Base64UrlEncoder.Encode(key.Modulus!), e = Base64UrlEncoder.Encode(key.Exponent!) } } };
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(body) });
            }
        }
    }
}
