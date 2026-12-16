using System.Security.Claims;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;
using Niobium.Platform.Identity;

namespace Niobium.Identity.API
{
    /// <summary>Separates a user's own Identity profile from explicitly authorized workload access.</summary>
    public sealed class ProfileServiceAuthorizor : IDisposable
    {
        private readonly PrincipalParser principalParser;
        private readonly IdentityAPIOptions configured;
        private readonly ILogger<Profile> logger;
        private readonly HttpClient? discoveryClient;
        private readonly ConfigurationManager<OpenIdConnectConfiguration>? configurationManager;

        public ProfileServiceAuthorizor(PrincipalParser principalParser, IHttpClientFactory httpClientFactory,
            IOptions<IdentityAPIOptions> options, ILogger<Profile> logger)
        {
            this.principalParser = principalParser;
            this.configured = options.Value;
            this.logger = logger;
            if (this.configured.TenantID is { } tenant && tenant != Guid.Empty)
            {
                this.discoveryClient = httpClientFactory.CreateClient(Constants.DefaultHttpClientName);
                // Metadata retrieval never carries the caller's bearer credential.
                this.discoveryClient.DefaultRequestHeaders.Authorization = null;
                this.configurationManager = new ConfigurationManager<OpenIdConnectConfiguration>(
                    $"https://login.microsoftonline.com/{tenant:D}/v2.0/.well-known/openid-configuration",
                    new OpenIdConnectConfigurationRetriever(),
                    new HttpDocumentRetriever(this.discoveryClient) { RequireHttps = true });
            }
        }

        public Task<bool> CheckPermissionAsync(string token, Guid tenant, Guid user, CancellationToken cancellationToken)
            => this.CheckPermissionAsync(token, tenant, user, ProfileOperation.Read, cancellationToken);

        public async Task<bool> CheckPermissionAsync(string token, Guid tenant, Guid user,
            ProfileOperation operation, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (String.IsNullOrWhiteSpace(token) || token.Length > 65536 || tenant == Guid.Empty || user == Guid.Empty
                || !Enum.IsDefined(operation))
                return false;

            bool ownProfile = await this.CheckClientTokenAsync(token, tenant, user, cancellationToken);
            if (ownProfile)
                return true;

            return await this.CheckServicePrincipalAsync(token, operation, cancellationToken);
        }

        private async Task<bool> CheckClientTokenAsync(string token, Guid tenant, Guid user, CancellationToken cancellationToken)
        {
            try
            {
                // The route partition is the Identity integration, never an arbitrary/no-audience token.
                ClaimsPrincipal principal = await this.principalParser.ParseIdentityAssertionAsync(token, tenant.ToString("D"), cancellationToken);
                return principal.TryGetClaim<Guid>(ClaimTypes.Sid, out Guid subject) && subject == user;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Niobium.ApplicationException)
            {
                return false;
            }
        }

        private async Task<bool> CheckServicePrincipalAsync(string token, ProfileOperation operation,
            CancellationToken cancellationToken)
        {
            if (!this.configured.HasValidProfilePolicy() || this.configurationManager == null)
                return false;

            Guid directory = this.configured.TenantID!.Value;
            Guid resource = this.configured.ApplicationID!.Value;
            string issuerV1 = $"https://sts.windows.net/{directory:D}/";
            string issuerV2 = $"https://login.microsoftonline.com/{directory:D}/v2.0";
            try
            {
                // The library handles refresh, key rollover and concurrent retrieval. There is no process-static key set.
                _ = await this.configurationManager.GetConfigurationAsync(cancellationToken);
                TokenValidationParameters validation = new()
                {
                    ConfigurationManager = this.configurationManager,
                    ValidateIssuerSigningKey = true,
                    RequireSignedTokens = true,
                    ValidAlgorithms = [SecurityAlgorithms.RsaSha256],
                    ValidateIssuer = true,
                    IssuerValidator = (issuer, _, _) => issuer == issuerV1 || issuer == issuerV2
                        ? issuer : throw new SecurityTokenInvalidIssuerException("Invalid Profile workload issuer."),
                    ValidateAudience = true,
                    RequireAudience = true,
                    ValidAudiences = [$"api://{resource:D}", resource.ToString("D")],
                    IgnoreTrailingSlashWhenValidatingAudience = false,
                    RequireExpirationTime = true,
                    ValidateLifetime = true,
                    ClockSkew = TimeSpan.FromMinutes(1),
                    IncludeTokenOnFailedValidation = false,
                };
                TokenValidationResult result = await new JsonWebTokenHandler { MapInboundClaims = false, MaximumTokenSizeInBytes = 65536 }
                    .ValidateTokenAsync(token, validation);
                cancellationToken.ThrowIfCancellationRequested();
                if (!result.IsValid || result.SecurityToken is not JsonWebToken jwt)
                    return false;

                ClaimsPrincipal principal = new(result.ClaimsIdentity);
                if (Single(principal, "idtyp") != "app" || principal.HasClaim(claim => claim.Type == "scp")
                    || !Guid.TryParse(Single(principal, "tid"), out Guid tokenTenant) || tokenTenant != directory)
                    return false;

                string? version = Single(principal, "ver");
                string? clientClaim;
                string expectedIssuer;
                string expectedAudience;
                if (version == "1.0")
                {
                    clientClaim = Single(principal, "appid");
                    expectedIssuer = issuerV1;
                    expectedAudience = $"api://{resource:D}";
                }
                else if (version == "2.0")
                {
                    clientClaim = Single(principal, "azp");
                    expectedIssuer = issuerV2;
                    expectedAudience = resource.ToString("D");
                }
                else
                    return false;

                if (jwt.Issuer != expectedIssuer || !jwt.Audiences.SequenceEqual([expectedAudience], StringComparer.Ordinal)
                    || !Guid.TryParse(clientClaim, out Guid clientId) || clientId == Guid.Empty)
                    return false;

                // A trusted backend authorizes the business operation across logical apps.
                // The route still selects the storage partition. User assertions stay app-bound.
                ProfileWorkloadClient? grant = this.configured.TrustedProfileClients.SingleOrDefault(
                    client => client.ClientId == clientId);
                if (grant == null
                    || (operation == ProfileOperation.Read ? !grant.CanRead : !grant.CanWrite))
                    return false;

                return grant.RequiredRole == null || principal.HasClaim("roles", grant.RequiredRole);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception)
            {
                // Do not log token contents or token-validation exceptions, which can contain sensitive input.
                this.logger.LogWarning("Profile workload credential validation could not be completed.");
                return false;
            }
        }

        private static string? Single(ClaimsPrincipal principal, string type)
        {
            Claim[] claims = principal.FindAll(type).ToArray();
            return claims.Length == 1 ? claims[0].Value : null;
        }

        public void Dispose() => this.discoveryClient?.Dispose();
    }
}
