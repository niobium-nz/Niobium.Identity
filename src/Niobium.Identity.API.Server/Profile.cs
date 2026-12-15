using System.Net;
using System.Text.Json;
using Azure;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Azure.Functions.Worker;
using Niobium.Platform;

namespace Niobium.Identity.API.Server
{
    public class Profile(ProfileRepository repo, ProfileServiceAuthorizor authorizor)
    {
        [Function(nameof(GetProfile))]
        public async Task<IActionResult> GetProfile(
            [HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = Constants.DefaultProfileEndpoint + "/{tenant}/{user}")] HttpRequest req,
            Guid tenant,
            Guid user,
            CancellationToken cancellationToken)
        {
            req.HttpContext.Response.Headers.CacheControl = "no-store";
            if (!req.TryParseAuthorizationHeader(out string inputScheme, out string token)
                || inputScheme != AuthenticationScheme.BearerLoginScheme
                || String.IsNullOrWhiteSpace(token))
            {
                return new UnauthorizedResult();
            }

            bool permissionGrant = await authorizor.CheckPermissionAsync(token, tenant, user, ProfileOperation.Read, cancellationToken);
            if (!permissionGrant)
            {
                return new BearerForbidResult();
            }

            Dictionary<string, object>? profile;
            try
            {
                profile = await repo.FindAsync(tenant, user, cancellationToken);
            }
            catch (RequestFailedException)
            {
                return new StatusCodeResult(StatusCodes.Status503ServiceUnavailable);
            }
            if (profile == null)
            {
                // Consumers must distinguish an authorized miss from an unknown route.
                req.HttpContext.Response.Headers["Niobium-Profile"] = "missing";
                return new NotFoundResult();
            }

            if (profile.TryGetValue(Database.StorageTable.Constants.AzureTableETagKey, out object? etag))
            {
                profile.Add(nameof(EntityKeyKind.ETag), etag);
                profile.Remove(Database.StorageTable.Constants.AzureTableETagKey);
            }

            return new OkObjectResult(profile);
        }

        [Function(nameof(SetProfile))]
        public async Task<IActionResult> SetProfile(
            [HttpTrigger(AuthorizationLevel.Anonymous, "put", Route = Constants.DefaultProfileEndpoint + "/{tenant}/{user}")] HttpRequest req,
            Guid tenant,
            Guid user,
            CancellationToken cancellationToken)
        {
            req.HttpContext.Response.Headers.CacheControl = "no-store";
            if (!req.TryParseAuthorizationHeader(out string inputScheme, out string token)
                || inputScheme != AuthenticationScheme.BearerLoginScheme
                || String.IsNullOrWhiteSpace(token))
            {
                return new UnauthorizedResult();
            }

            bool permissionGrant = await authorizor.CheckPermissionAsync(token, tenant, user, ProfileOperation.Write, cancellationToken);
            if (!permissionGrant)
            {
                return new BearerForbidResult();
            }

            bool create = req.Headers.ContainsKey("If-None-Match");
            if ((create && req.Headers.IfNoneMatch.ToString() != "*") || req.Headers.ContainsKey("If-Match"))
                return new BadRequestResult();

            Dictionary<string, object>? profile;
            try
            {
                profile = await ReadProfileAsync(req, create, cancellationToken);
            }
            catch (JsonException)
            {
                return new BadRequestResult();
            }
            if (profile == null)
                return new BadRequestResult();

            profile[nameof(EntityKeyKind.PartitionKey)] = tenant.ToString();
            profile[nameof(EntityKeyKind.RowKey)] = user.ToString();
            try
            {
                if (create)
                {
                    // A single Table Add arbitrates simultaneous registrations. Never replace a winner.
                    await repo.CreateAsync(profile, replaceIfExist: false, cancellationToken: cancellationToken);
                    return new StatusCodeResult(StatusCodes.Status201Created);
                }

                await repo.UpdateAsync(profile, preconditionCheck: profile.ContainsKey(nameof(EntityKeyKind.ETag)),
                    mergeIfExists: true, cancellationToken: cancellationToken);
                return new OkResult();
            }
            catch (RequestFailedException e) when (!create && e.Status == StatusCodes.Status404NotFound)
            {
                return new NotFoundResult();
            }
            catch (RequestFailedException e) when (e.Status == StatusCodes.Status412PreconditionFailed
                || (create && e.Status == StatusCodes.Status409Conflict))
            {
                return new StatusCodeResult(StatusCodes.Status412PreconditionFailed);
            }
            catch (HttpRequestException e) when (e.StatusCode == HttpStatusCode.PreconditionFailed
                || (create && e.StatusCode == HttpStatusCode.Conflict))
            {
                return new StatusCodeResult(StatusCodes.Status412PreconditionFailed);
            }
        }

        private static async Task<Dictionary<string, object>?> ReadProfileAsync(HttpRequest request, bool create,
            CancellationToken cancellationToken)
        {
            if (!request.HasJsonContentType())
                return null;

            JsonElement body = await request.ReadFromJsonAsync<JsonElement>(cancellationToken);
            if (body.ValueKind != JsonValueKind.Object)
                return null;

            // The generic Table dictionary requires CLR scalar values, not boxed JsonElements.
            Dictionary<string, object> result = new(StringComparer.OrdinalIgnoreCase);
            foreach (JsonProperty field in body.EnumerateObject())
            {
                string name = field.Name;
                if (name.Equals(nameof(EntityKeyKind.PartitionKey), StringComparison.OrdinalIgnoreCase)
                    || name.Equals(nameof(EntityKeyKind.RowKey), StringComparison.OrdinalIgnoreCase)
                    || name.Equals(nameof(EntityKeyKind.Timestamp), StringComparison.OrdinalIgnoreCase)
                    || field.Value.ValueKind == JsonValueKind.Null)
                    continue;

                if (name.Equals(nameof(EntityKeyKind.ETag), StringComparison.OrdinalIgnoreCase))
                {
                    if (create || field.Value.ValueKind != JsonValueKind.String)
                        return null;
                    if (String.IsNullOrWhiteSpace(field.Value.GetString()))
                        continue;
                    name = nameof(EntityKeyKind.ETag);
                }

                object? scalar = field.Value.ValueKind switch
                {
                    JsonValueKind.String => field.Value.GetString(),
                    JsonValueKind.True or JsonValueKind.False => field.Value.GetBoolean(),
                    JsonValueKind.Number when field.Value.TryGetInt64(out long integer) => integer,
                    JsonValueKind.Number when field.Value.TryGetDouble(out double number) && Double.IsFinite(number) => number,
                    _ => null,
                };
                if (scalar == null || String.IsNullOrWhiteSpace(name) || name.Contains('@')
                    || name.StartsWith("odata.", StringComparison.OrdinalIgnoreCase) || !result.TryAdd(name, scalar))
                    return null;
            }
            return result.Count > (result.ContainsKey(nameof(EntityKeyKind.ETag)) ? 1 : 0) ? result : null;
        }
    }
}
