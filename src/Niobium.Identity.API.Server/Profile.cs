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
            catch (Exception error) when (error is RequestFailedException or HttpRequestException)
            {
                return new StatusCodeResult(StatusCodes.Status503ServiceUnavailable);
            }
            if (profile == null)
            {
                // Consumers must distinguish an authorized miss from an unknown route.
                req.HttpContext.Response.Headers["Niobium-Profile"] = "missing";
                return new NotFoundResult();
            }

            if (!TryGetStoredBusinessNames(profile, out _))
            {
                // Do not serialize conflicting durable fields or allow a typed consumer to
                // silently choose one. Never alter the historical record in a read.
                req.HttpContext.Response.Headers["Niobium-Profile"] = "ambiguous";
                return new ConflictResult();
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
                    try
                    {
                        await repo.CreateAsync(profile, replaceIfExist: false, cancellationToken: cancellationToken);
                    }
                    catch (RepositoryFailureException failure) when (failure is
                        { Kind: RepositoryFailureKind.AlreadyExists, WriteOutcome: RepositoryWriteOutcome.NotCommitted })
                    {
                        return new StatusCodeResult(StatusCodes.Status412PreconditionFailed);
                    }
                    return new StatusCodeResult(StatusCodes.Status201Created);
                }

                Dictionary<string, object>? existing;
                try
                {
                    // The authority may inspect the exact target after authorizing this WRITE.
                    // It does not confer external read access on a write-only workload.
                    existing = await repo.FindAsync(tenant, user, cancellationToken);
                }
                catch (Exception error) when (error is RequestFailedException or HttpRequestException)
                {
                    return new StatusCodeResult(StatusCodes.Status503ServiceUnavailable);
                }
                if (existing == null)
                    return new NotFoundResult();
                if (!TryGetStoredBusinessNames(existing, out Dictionary<string, string> storedNames))
                    return new ConflictResult();
                if (!existing.TryGetValue(Database.StorageTable.Constants.AzureTableETagKey, out object? storedTag)
                    || storedTag is not string observedTag || String.IsNullOrWhiteSpace(observedTag) || observedTag == "*")
                    return new StatusCodeResult(StatusCodes.Status503ServiceUnavailable);
                if (profile.TryGetValue(nameof(EntityKeyKind.ETag), out object? requestedTag)
                    && !String.Equals(requestedTag as string, observedTag, StringComparison.Ordinal))
                    return new StatusCodeResult(StatusCodes.Status412PreconditionFailed);

                Dictionary<string, object> merge = new(StringComparer.Ordinal);
                foreach (KeyValuePair<string, object> field in profile)
                {
                    if (field.Key is nameof(EntityKeyKind.PartitionKey) or nameof(EntityKeyKind.RowKey) or nameof(EntityKeyKind.ETag))
                        continue;
                    // Existing logical fields retain their exact persisted spelling. New fields
                    // keep the authority-defined submitted name; this is not a row migration.
                    merge.Add(storedNames.TryGetValue(field.Key, out string? storedName) ? storedName : field.Key, field.Value);
                }
                merge[nameof(EntityKeyKind.PartitionKey)] = tenant.ToString("D");
                merge[nameof(EntityKeyKind.RowKey)] = user.ToString("D");
                // A concurrent first write of another spelling must never win together with
                // this merge against the same observed row. No wildcard/unchecked update.
                merge[nameof(EntityKeyKind.ETag)] = observedTag;
                try
                {
                    await repo.UpdateAsync(merge, preconditionCheck: true, mergeIfExists: true, cancellationToken: cancellationToken);
                }
                catch (RepositoryFailureException failure) when (failure is
                    { Kind: RepositoryFailureKind.StaleVersion, WriteOutcome: RepositoryWriteOutcome.NotCommitted })
                {
                    return new StatusCodeResult(StatusCodes.Status412PreconditionFailed);
                }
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
            catch (HttpRequestException e) when (!create && e.StatusCode == HttpStatusCode.NotFound)
            {
                return new NotFoundResult();
            }
            catch (HttpRequestException e) when (e.StatusCode == HttpStatusCode.PreconditionFailed
                || (create && e.StatusCode == HttpStatusCode.Conflict))
            {
                return new StatusCodeResult(StatusCodes.Status412PreconditionFailed);
            }
        }

        private static bool TryGetStoredBusinessNames(Dictionary<string, object> profile,
            out Dictionary<string, string> businessNames)
        {
            businessNames = new(StringComparer.OrdinalIgnoreCase);
            HashSet<string> logicalNames = new(StringComparer.OrdinalIgnoreCase);
            foreach (string name in profile.Keys)
            {
                if (String.IsNullOrWhiteSpace(name) || !logicalNames.Add(name))
                    return false;
                if (name is nameof(EntityKeyKind.PartitionKey) or nameof(EntityKeyKind.RowKey) or nameof(EntityKeyKind.Timestamp)
                    || name == Database.StorageTable.Constants.AzureTableETagKey)
                    continue;
                // The storage-native ETag is projected to the public ETag key. A historical
                // business property masquerading as any reserved metadata is ambiguous.
                if (name.Equals(nameof(EntityKeyKind.ETag), StringComparison.OrdinalIgnoreCase)
                    || name.Equals(nameof(EntityKeyKind.PartitionKey), StringComparison.OrdinalIgnoreCase)
                    || name.Equals(nameof(EntityKeyKind.RowKey), StringComparison.OrdinalIgnoreCase)
                    || name.Equals(nameof(EntityKeyKind.Timestamp), StringComparison.OrdinalIgnoreCase)
                    || name.Contains('@') || name.StartsWith("odata.", StringComparison.OrdinalIgnoreCase))
                    return false;
                businessNames.Add(name, name);
            }
            return true;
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
            HashSet<string> logicalNames = new(StringComparer.OrdinalIgnoreCase);
            foreach (JsonProperty field in body.EnumerateObject())
            {
                string name = field.Name;
                // Uniqueness must precede dropping nulls and server-owned metadata,
                // otherwise the same logical key can occur twice in the submitted object.
                if (String.IsNullOrWhiteSpace(name) || !logicalNames.Add(name))
                    return null;
                if (name.Equals(nameof(EntityKeyKind.PartitionKey), StringComparison.OrdinalIgnoreCase)
                    || name.Equals(nameof(EntityKeyKind.RowKey), StringComparison.OrdinalIgnoreCase)
                    || name.Equals(nameof(EntityKeyKind.Timestamp), StringComparison.OrdinalIgnoreCase))
                    continue;

                if (name.Equals(nameof(EntityKeyKind.ETag), StringComparison.OrdinalIgnoreCase))
                {
                    if (field.Value.ValueKind == JsonValueKind.Null)
                        continue;
                    if (create || field.Value.ValueKind != JsonValueKind.String || field.Value.GetString() == "*")
                        return null;
                    if (String.IsNullOrWhiteSpace(field.Value.GetString()))
                        continue;
                    name = nameof(EntityKeyKind.ETag);
                }
                if (name.Contains('@') || name.StartsWith("odata.", StringComparison.OrdinalIgnoreCase))
                    return null;
                if (field.Value.ValueKind == JsonValueKind.Null)
                    continue;

                object? scalar = field.Value.ValueKind switch
                {
                    JsonValueKind.String => field.Value.GetString(),
                    JsonValueKind.True or JsonValueKind.False => field.Value.GetBoolean(),
                    JsonValueKind.Number when field.Value.TryGetInt64(out long integer) => integer,
                    JsonValueKind.Number when field.Value.TryGetDouble(out double number) && Double.IsFinite(number) => number,
                    _ => null,
                };
                if (scalar == null || !result.TryAdd(name, scalar))
                    return null;
            }
            return result.Count > (result.ContainsKey(nameof(EntityKeyKind.ETag)) ? 1 : 0) ? result : null;
        }
    }
}
