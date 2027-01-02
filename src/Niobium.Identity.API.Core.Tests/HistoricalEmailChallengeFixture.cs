using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Niobium.Identity.API.Server
{
    internal sealed class HistoricalEmailChallengeFixture(IEmailRegistration registration)
    {
        private const int MaximumBody = 1024;
        private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
        {
            MaxDepth = 2,
            AllowDuplicateProperties = false,
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        };

        public async Task<IActionResult> RunAsync(
            HttpRequest request,
            Guid application, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(request);
            request.HttpContext.Response.Headers.CacheControl = "no-store";
            if (!request.HasJsonContentType() || request.ContentLength is > MaximumBody
                || request.QueryString.HasValue || request.Headers.ContainsKey("Authorization"))
                return new BadRequestResult();

            ChallengeRequest? input;
            try
            {
                byte[] body = new byte[MaximumBody + 1];
                try
                {
                    int total = 0;
                    while (total < body.Length)
                    {
                        int count = await request.Body.ReadAsync(body.AsMemory(total), cancellationToken);
                        if (count == 0)
                            break;
                        total += count;
                    }
                    if (total > MaximumBody)
                        return new BadRequestResult();
                    input = JsonSerializer.Deserialize<ChallengeRequest>(body.AsSpan(0, total), Json);
                }
                finally
                {
                    System.Security.Cryptography.CryptographicOperations.ZeroMemory(body);
                }
            }
            catch (JsonException)
            {
                return new BadRequestResult();
            }
            if (input == null)
                return new BadRequestResult();
            EmailChallengeResult result = await registration.RequestAsync(application, input.Email, cancellationToken);
            return result.Status switch
            {
                EmailChallengeStatus.Accepted => new ObjectResult(new { challengeId = result.Challenge })
                    { StatusCode = StatusCodes.Status202Accepted },
                EmailChallengeStatus.Invalid => new BadRequestResult(),
                EmailChallengeStatus.Disabled => new NotFoundResult(),
                EmailChallengeStatus.Limited => new StatusCodeResult(StatusCodes.Status429TooManyRequests),
                _ => new StatusCodeResult(StatusCodes.Status503ServiceUnavailable),
            };
        }

        private sealed class ChallengeRequest
        {
            public string? Email { get; init; }
        }
    }
}
